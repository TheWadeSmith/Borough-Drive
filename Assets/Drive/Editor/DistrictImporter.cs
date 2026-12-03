using System.IO;
using System.Text;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

[ScriptedImporter(25,"borough")]
public class DistrictImporter : ScriptedImporter
{
    public override void OnImportAsset(AssetImportContext ctx)
    {
        using var file = new BinaryReader(File.OpenRead(ctx.assetPath));
        var root = new GameObject(ctx.assetPath.Contains("/Frederick/")?"Downtown Frederick":"Financial District");
        const string streetMaterialPath="Assets/Drive/Streetscape.mat";
        ctx.DependsOnArtifact(streetMaterialPath);
        ctx.DependsOnArtifact("Assets/Resources/StoreGlass.shader");
        var material=UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(streetMaterialPath);
        if(!material)throw new InvalidDataException("Missing district material "+streetMaterialPath);
        string layoutPath = Path.GetDirectoryName(ctx.assetPath).Replace('\\','/')+"/Streets.json";
        ctx.DependsOnSourceAsset(layoutPath);
        var map=JsonUtility.FromJson<DistrictData>(File.ReadAllText(layoutPath));
        const string leafShader="Assets/Drive/StreetFoliage.shader",leafTexture="Assets/Resources/PlantSprays.png";
        ctx.DependsOnSourceAsset(leafShader);ctx.DependsOnSourceAsset(leafTexture);
        var foliage=new Material(UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(leafShader)){mainTexture=UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(leafTexture)};
        ctx.AddObjectToAsset("Leaf sprays",foliage);
        const string coniferTexture="Assets/Resources/RegionalConiferSprays.png";
        ctx.DependsOnArtifact(coniferTexture);
        const string signShader="Assets/Resources/PrintedSign.shader";
        ctx.DependsOnArtifact(signShader);
        Texture2D Atlas(string name){
            string path=Path.Combine(Path.GetDirectoryName(layoutPath),name+".png").Replace('\\','/');
            ctx.DependsOnArtifact(path);
            return ctx.GetReferenceToAssetMainObject(path) as Texture2D;
        }
        const string landmarkShader="Assets/Resources/LandmarkExterior.shader";
        ctx.DependsOnArtifact(landmarkShader);
        Texture2D LandmarkTexture(string name){
            string path="Assets/Resources/LandmarkSurfaces/"+name+".png";
            ctx.DependsOnArtifact(path);
            return ctx.GetReferenceToAssetMainObject(path) as Texture2D;
        }
        DistrictGeometry.Build(file,root,map,material,foliage,(key,obj)=>ctx.AddObjectToAsset(key,obj),
            mesh=>UnityEditor.PhysicsEditorMeshExtensions.SetPreBakeCollisionMesh(mesh,false,true),Atlas,UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(signShader),
            UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resources/StoreGlass.shader"),
            UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(landmarkShader),LandmarkTexture,
            coniferTexture:ctx.GetReferenceToAssetMainObject(coniferTexture) as Texture2D);
        ctx.AddObjectToAsset("district",root);
        ctx.SetMainObject(root);
    }
}

internal sealed class GroundcoverAtlasImportPolicy : AssetPostprocessor
{
    void OnPreprocessTexture()
    {
        if (!assetPath.EndsWith("/Finishes/groundcover-color.png", System.StringComparison.Ordinal))
            return;
        var importer = (TextureImporter)assetImporter;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Trilinear;
        importer.anisoLevel = 4;
    }
}
