# Working on Borough Drive

Clone the private repository with an account that has access. Install Git LFS before cloning so the large models, textures, districts and Unity packages download as real files.

```sh
git lfs install
git clone https://github.com/TheWadeSmith/Borough-Drive.git
cd Borough-Drive
git lfs pull
```

Open the cloned folder in Unity Hub using **Unity 6000.6.7f1** with Windows Build Support. Open `Assets/Scenes/FinancialDistrict.unity` and enter Play mode. Allow space for Unity's first import and its local Library. To play the accepted build immediately, download and extract the [Windows release](https://github.com/TheWadeSmith/Borough-Drive/releases/tag/alpha-1.23.0-frederick).

For a code-only review, set the environment variable `GIT_LFS_SKIP_SMUDGE=1` before cloning. The checkout will contain pointers for the large files. Before opening Unity, unset the variable and run `git lfs pull`. Use `git lfs track` for new large binary assets and commit the updated `.gitattributes` with the asset.

## Finding the code

| Path | Purpose |
| --- | --- |
| Assets/Drive | Gameplay, controllers, UI, traffic, multiplayer and editor build tools |
| Assets/Resources, Assets/StreamingAssets | Imported game content, built-in districts, audio and the packaged lobby helper |
| MapSource | Create Area Python generator, map inputs, observations and artwork |
| AreaTools | Bundled worker dependencies and verification resources |
| PrivateLobby | Relay helper source, Windows build script and dependencies |
| ArtSource | Editable Blender files, authoring scripts and audio tooling |
| Packages, ProjectSettings | Embedded Unity packages, dependency lock and project configuration |
| Docs/Development | Design briefs and historical handoffs, including their original workstation paths |

The release also contains companion authoring material from outside the Unity project, including regional art kits and pedestrian audio takes. Imported game assets are in the project tree.

## Building on Windows

From PowerShell in the repository root, with the project closed in other Unity processes, run the command below. Adjust the editor path to your Unity Hub installation. The build entry point writes `Build/Windows/Borough Drive.exe` by default. Set `BOROUGH_BUILD_PATH` to an absolute executable path to choose another output drive.

```powershell
& 'C:/Program Files/Unity/Hub/Editor/6000.6.7f1/Editor/Unity.exe' -batchmode -quit -projectPath (Get-Location).Path -executeMethod BuildDrive.WindowsBuild -logFile build.log
```

The build postprocessor installs the Create Area worker alongside the game. See [Location Builder](../Location%20Builder.md) for location authoring. Some authoring and QA scripts reference the original workstation. Adjust those paths for your checkout. The released Windows ZIP is the previously accepted Frederick build. The source snapshot captures the editable project at handoff.

## ALPHA versions

Each first-parent commit on `main` advances the patch number by one from the Frederick release, `alpha-1.23.0-frederick`. For example, its first successor builds as **ALPHA v1.23.1**. Merging a pull request with a merge commit or squash counts as one update. Rebuilding a clean commit produces the same version on another Windows checkout. Keep the release branch history intact. A shallow checkout needs history back to Frederick. Git LFS assets must be available for a player build.

Local gameplay, content, worker, build-tool or project settings edits preview the next patch. Uncommitted edits share that preview number. Branches can preview the same number before integration. For publication, build the clean merged commit on `main` and tag that commit `alpha-1.23.<patch>-<short-description>`. Use the same numeric version in the ZIP name. The Git tag records the release and the build calculates the number from history.

Play mode, File → Build Profiles and `BuildDrive.WindowsBuild` resolve the version automatically. The title and pause menu read Unity’s player version. After the area worker is installed, its bundled Python checks the Windows launcher’s file and product versions against the number resolved at build start. It updates those version fields when necessary and preserves the other resource metadata before signing or packaging. The multiplayer protocol has its own compatibility version.

## Working together

Make feature branches and open pull requests against `main`. Keep Unity assets and their `.meta` files together. The project includes third-party content under its original licenses. For changes needing a gameplay check, use Downtown Frederick and keep the check focused, muted and in the background.
