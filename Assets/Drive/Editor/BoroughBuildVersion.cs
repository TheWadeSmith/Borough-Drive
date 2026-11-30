using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Callbacks;
using UnityEngine;

public sealed class BoroughBuildVersion : BuildPlayerProcessor
{
    // Peeled commit of alpha-1.23.0-frederick. A full clone works without fetching tag refs.
    const string Frederick = "33b3d538963c73d1b3f9b93952a36e7cfb0c6d35";
    const string Settings = "ProjectSettings/ProjectSettings.asset";
    const string Original = "BoroughBuildVersion.original";
    const string Expected = "BoroughBuildVersion.expectedBuildVersion";
    static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

    static string Run(string program, string arguments)
    {
        var info = new ProcessStartInfo(program, arguments) {
            WorkingDirectory = ProjectRoot, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string result = output.GetAwaiter().GetResult().Trim();
        string detail = error.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
            throw new BuildFailedException(program + " " + arguments + " failed. " + detail);
        return result;
    }

    static bool HasLocalChanges()
    {
        // A build can temporarily serialize bundleVersion. Count edits to all other
        // settings, including staged edits, without counting our own derived number.
        if (Run("git", "status --porcelain --untracked-files=normal -- Assets Packages ProjectSettings MapSource AreaTools ArtSource PrivateLobby Locations Tools :(exclude)" + Settings).Length != 0)
            return true;
        string settings = Run("git", "diff --no-ext-diff --unified=0 HEAD -- " + Settings);
        foreach (string line in settings.Split('\n')) {
            if (line.Length == 0 || line.StartsWith("+++ ") || line.StartsWith("--- ")) continue;
            if ((line[0] == '+' || line[0] == '-') && !line.Substring(1).TrimStart().StartsWith("bundleVersion:", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal static string Resolve()
    {
        string count = Run("git", "rev-list --count --first-parent " + Frederick + "..HEAD");
        if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int updates) ||
            Run("git", "rev-parse HEAD~" + count) != Frederick)
            throw new BuildFailedException("Borough Drive requires first-parent history back to alpha-1.23.0-frederick. Use a full clone or deepen this checkout.");
        if (HasLocalChanges()) updates++;
        if (updates > ushort.MaxValue) throw new BuildFailedException("Start a new version series before exceeding the Windows patch field.");
        return "1.23." + updates.ToString(CultureInfo.InvariantCulture);
    }

    static void SetForSession(string version)
    {
        if (SessionState.GetString(Original, "") == "")
            SessionState.SetString(Original, PlayerSettings.bundleVersion);
        if (PlayerSettings.bundleVersion != version) PlayerSettings.bundleVersion = version;
        UnityEngine.Debug.Log("Borough Drive ALPHA v" + version);
    }

    static void Restore()
    {
        string previous = SessionState.GetString(Original, "");
        if (previous.Length == 0) return;
        if (PlayerSettings.bundleVersion != previous) PlayerSettings.bundleVersion = previous;
        SessionState.EraseString(Original);
        SessionState.EraseString(Expected);
    }

    [InitializeOnLoadMethod]
    static void Register()
    {
        EditorApplication.playModeStateChanged += state => {
            if (state == PlayModeStateChange.ExitingEditMode) SetForSession(Resolve());
            if (state == PlayModeStateChange.EnteredEditMode) Restore();
        };
        // Postprocess callbacks may be skipped on a cancelled or failed build.
        EditorApplication.update += () => {
            if (!BuildPipeline.isBuildingPlayer && !EditorApplication.isPlayingOrWillChangePlaymode)
                Restore();
        };
    }

    static void CheckVersionNotes(string version, BuildPlayerOptions build)
    {
        var catalog = BoroughVersionLog.Read(Path.Combine(Application.dataPath, "StreamingAssets"));
        var recorded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in catalog.entries) recorded.Add(entry.version);

        int patch = new Version(version).Build;
        var missing = new List<string>();
        for (int i = 1; i <= patch; i++) {
            string number = "1.23." + i.ToString(CultureInfo.InvariantCulture);
            if (!recorded.Contains(number)) missing.Add(number);
        }
        if (missing.Count == 0) return;

        string message = "Add notes for ALPHA " + string.Join(", ", missing) +
            " to Assets/StreamingAssets/VersionLog.json.";
        string release = Environment.GetEnvironmentVariable("BOROUGH_RELEASE_BUILD");
        bool productionWindows = build.target == BuildTarget.StandaloneWindows64 &&
            (build.options & BuildOptions.Development) == 0;
        if (release == "1" || (release != "0" && productionWindows))
            throw new BuildFailedException(message);
        UnityEngine.Debug.LogWarning(message);
    }

    public override void PrepareForBuild(BuildPlayerContext context)
    {
        string version = Resolve();
        CheckVersionNotes(version, context.BuildPlayerOptions);
        SetForSession(version);
        SessionState.SetString(Expected, version);
    }

    [PostProcessBuild(1000)]
    public static void Finish(BuildTarget platform, string output)
    {
        try {
            if (platform != BuildTarget.StandaloneWindows64) return;
            var player = Path.GetFullPath(output);
            string python = Path.Combine(Path.GetDirectoryName(player), "AreaBuilder", "Runtime", "python.exe");
            string version = SessionState.GetString(Expected, "");
            if (version.Length == 0 || PlayerSettings.bundleVersion != version)
                throw new BuildFailedException("Unity's player version changed after build preparation. Expected " + version + ", found " + PlayerSettings.bundleVersion);
            Run(python, "-I Tools/stamp_windows_version.py \"" + player + "\" " + version);
            var metadata = FileVersionInfo.GetVersionInfo(player);
            var fixedVersion = new Version(version + ".0");
            if (metadata.FileVersion != version || metadata.ProductVersion != version ||
                new Version(metadata.FileMajorPart, metadata.FileMinorPart, metadata.FileBuildPart, metadata.FilePrivatePart) != fixedVersion ||
                new Version(metadata.ProductMajorPart, metadata.ProductMinorPart, metadata.ProductBuildPart, metadata.ProductPrivatePart) != fixedVersion)
                throw new BuildFailedException("Windows launcher version verification failed for " + player);
        } finally {
            Restore();
        }
    }
}
