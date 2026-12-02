using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Callbacks;

// The standalone worker ships beside the player. The same data baker also serves editor authoring.
public static class AreaToolsBuild
{
    [InitializeOnLoadMethod]
    static void ConfigureEditor(){
        EditorApplication.playModeStateChanged+=state=>{
            if(state==PlayModeStateChange.ExitingEditMode)InstallAt("Library/AreaBuilder");
        };
    }
    [PostProcessBuild(50)]
    public static void Install(BuildTarget platform,string executable)
    {
        if(platform!=BuildTarget.StandaloneWindows64)return;
        string player=Path.GetDirectoryName(executable);
        InstallAt(Path.Combine(player,"AreaBuilder"));
        InstallParkChecks(player);
    }

    public static void InstallParkChecks(string player)
    {
        const string source="AreaTools/ParkVerification";
        string target=Path.Combine(player,"Verification");
        foreach(var file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){
            string destination=Path.Combine(target,file.Substring(source.Length+1));
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            File.Copy(file,destination,true);
        }
    }

    public static void InstallAt(string target)
    {
        Directory.CreateDirectory(target);
        File.Delete(Path.Combine(target,"GeneratorFingerprint.txt"));
        string runtime=Path.Combine(target,"Runtime");
        if(!Directory.Exists(runtime))ZipFile.ExtractToDirectory("AreaTools/runtime.zip",runtime);
        else{
            using var zip=ZipFile.OpenRead("AreaTools/runtime.zip");
            foreach(var entry in zip.Entries){
                if(string.IsNullOrEmpty(entry.Name))continue;
                string dest=Path.Combine(runtime,entry.FullName);
                if(File.Exists(dest)&&new FileInfo(dest).Length==entry.Length)continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                entry.ExtractToFile(dest,true);
            }
        }
        foreach(string extra in new[]{"AreaTools/zstandard.zip","AreaTools/pmtiles-reader.zip"}){
            using var bundle=ZipFile.OpenRead(extra);
            foreach(var entry in bundle.Entries){
                string dest=Path.Combine(runtime,"packages",entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                entry.ExtractToFile(dest,true);
            }
        }
        string scripts=Path.Combine(target,"MapSource");
        Directory.CreateDirectory(scripts);
        foreach(var file in Directory.GetFiles("MapSource","*.py"))File.Copy(file,Path.Combine(scripts,Path.GetFileName(file)),true);
        foreach(var data in new[]{"country-areas.json.gz","building-tile-index.csv.gz","forecourt-parts.json","entrance-observations.json","face-finish-observations.json","world-hardware.json","regional-assets.v1.json","regional-assets.v1.sha256","Building footprint license.txt"})
            File.Copy(Path.Combine("MapSource",data),Path.Combine(scripts,data),true);
        // These authored meshes and finishes are consumed directly by the packaged area worker.
        File.Copy("MapSource/StreetSections.json",Path.Combine(scripts,"StreetSections.json"),true);
        foreach(var assets in new[]{("StreetSections","*.obj"),("StreetFinishes","*.png")}){
            var art=Directory.CreateDirectory(Path.Combine(scripts,assets.Item1));
            foreach(var file in Directory.GetFiles(Path.Combine("MapSource",assets.Item1),assets.Item2))
                File.Copy(file,Path.Combine(art.FullName,Path.GetFileName(file)),true);
        }
        var kitRoot=Directory.CreateDirectory(Path.Combine(scripts,"RegionalKits"));
        File.Copy("MapSource/RegionalKits/elevation-parts.json",Path.Combine(kitRoot.FullName,"elevation-parts.json"),true);
        foreach(string kit in Directory.GetDirectories("MapSource/RegionalKits")){
            var dest=Directory.CreateDirectory(Path.Combine(scripts,"RegionalKits",Path.GetFileName(kit)));
            File.Copy(Path.Combine(kit,"meshes.json"),Path.Combine(dest.FullName,"meshes.json"),true);
        }
        var models=Directory.CreateDirectory(Path.Combine(scripts,"PhotoModels"));
        var facades=Directory.CreateDirectory(Path.Combine(scripts,"FacadeEvidence"));
        var pdfLib=Directory.CreateDirectory(Path.Combine(scripts,"InventoryPDF"));
        foreach(var file in Directory.GetFiles("MapSource/InventoryPDF","*",SearchOption.AllDirectories)){
            if(file.EndsWith(".pyc"))continue;
            var dest=Path.Combine(pdfLib.FullName,Path.GetRelativePath("MapSource/InventoryPDF",file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(file,dest,true);
        }
        foreach(var file in Directory.GetFiles("MapSource/FacadeEvidence","*.json"))
            File.Copy(file,Path.Combine(facades.FullName,Path.GetFileName(file)),true);
        foreach(var file in Directory.GetFiles("MapSource/PhotoModels"))File.Copy(file,Path.Combine(models.FullName,Path.GetFileName(file)),true);
        var landmarks=Directory.CreateDirectory(Path.Combine(scripts,"Landmarks"));
        foreach(var file in Directory.GetFiles("MapSource/Landmarks"))
            File.Copy(file,Path.Combine(landmarks.FullName,Path.GetFileName(file)),true);
        var marks=Directory.CreateDirectory(Path.Combine(scripts,"BrandMarks"));
        foreach(var file in Directory.GetFiles("MapSource/BrandMarks"))File.Copy(file,Path.Combine(marks.FullName,Path.GetFileName(file)),true);
        foreach(string pattern in new[]{"*-facades.json.gz","*-addresses.json.gz","*-roofs.geojson.gz"})
            foreach(var file in Directory.GetFiles("MapSource",pattern,SearchOption.AllDirectories))
                File.Copy(file,Path.Combine(scripts,Path.GetFileName(file)),true);
        string fonts=Path.Combine(target,"Assets","Resources");Directory.CreateDirectory(fonts);
        File.Copy("Assets/Resources/Interface.ttf",Path.Combine(fonts,"Interface.ttf"),true);
        File.Copy("Assets/Resources/MapPlaceIcons.png",Path.Combine(fonts,"MapPlaceIcons.png"),true);
        WriteGeneratorFingerprint(target,scripts,fonts);
    }

    static void WriteGeneratorFingerprint(string target,string scripts,string fonts){
        using var fingerprint=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fileHash=SHA256.Create();
        void Include(string name,string path){
            fingerprint.AppendData(Encoding.UTF8.GetBytes(name+"\n"));
            using var stream=File.OpenRead(path);
            fingerprint.AppendData(fileHash.ComputeHash(stream));
        }
        foreach(string folder in new[]{scripts,fonts}){
            var files=Directory.GetFiles(folder,"*",SearchOption.AllDirectories);
            Array.Sort(files,StringComparer.Ordinal);
            foreach(var file in files){
                if(file.EndsWith(".pyc",StringComparison.OrdinalIgnoreCase))continue;
                Include(Path.GetRelativePath(target,file).Replace('\\','/'),file);
            }
        }
        foreach(var archive in new[]{"AreaTools/runtime.zip","AreaTools/zstandard.zip","AreaTools/pmtiles-reader.zip"})
            Include(archive,archive);
        string revision=BitConverter.ToString(fingerprint.GetHashAndReset()).Replace("-","");
        File.WriteAllText(Path.Combine(target,"GeneratorFingerprint.txt"),revision);
    }
}

