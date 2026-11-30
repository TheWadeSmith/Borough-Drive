using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;

public static class BuildDrive
{
    const string ScenePath="Assets/Scenes/FinancialDistrict.unity";
    [MenuItem("Borough Drive/Rebuild district scene")]
    public static void MakeScene()
    {
        var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        var district=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Resources/District.borough");
        if(!district)throw new System.InvalidOperationException("Import the .borough district before rebuilding the scene.");
        PrefabUtility.InstantiatePrefab(district,scene);
        var sun=new GameObject("Late morning sun").AddComponent<Light>();sun.type=LightType.Directional;
        sun.transform.rotation=Quaternion.Euler(59,-124,0);sun.color=new Color(1,.96f,.86f);sun.intensity=1.05f;sun.shadows=LightShadows.Soft;sun.shadowStrength=.75f;sun.shadowBias=.045f;
        RenderSettings.sun=sun;RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.71f,.76f,.76f);
        var sky=AssetDatabase.LoadAssetAtPath<Material>("Assets/Drive/MaritimeSky.mat");
        if(!sky){sky=new Material(Shader.Find("Borough/MaritimeSky"));AssetDatabase.CreateAsset(sky,"Assets/Drive/MaritimeSky.mat");}
        RenderSettings.skybox=sky;
        var camera=new GameObject("Main Camera").AddComponent<Camera>();camera.tag="MainCamera";camera.nearClipPlane=.13f;camera.farClipPlane=470;camera.fieldOfView=61;
        camera.gameObject.AddComponent<AudioListener>();camera.clearFlags=CameraClearFlags.Skybox;
        var data=JsonUtility.FromJson<DistrictData>(Resources.Load<TextAsset>("Streets").text);
        var dir=Quaternion.Euler(0,data.spawn[2],0);
        var preview=new Vector3(data.spawn[0],0,data.spawn[1])-dir*Vector3.forward*6;
        preview.y=data.ground.Height(preview.x,preview.z)+3.6f;
        camera.transform.SetPositionAndRotation(preview,dir*Quaternion.Euler(9,0,0));
        new GameObject("Driving session").AddComponent<DistrictSession>().lens=camera;
        PlayerSettings.companyName="Borough Drive";PlayerSettings.productName="Borough Drive";
        PlayerSettings.defaultScreenWidth=1440;PlayerSettings.defaultScreenHeight=810;PlayerSettings.fullScreenMode=FullScreenMode.FullScreenWindow;PlayerSettings.resizableWindow=true;
        PlayerSettings.runInBackground=true;
        EditorSceneManager.SaveScene(scene,ScenePath);
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(ScenePath,true)};
        AssetDatabase.SaveAssets();
        Debug.Log("Borough Drive scene ready");
    }
    public static void RebuildNavigationAndPlayer(){
        BakePedestrians.Bake();
        BakePedestrians.Frederick();
        WindowsBuild();
    }
    public static void BuildLocationRelease(){
        var pack=System.Environment.GetEnvironmentVariable("BOROUGH_EXAMPLE_PACK");
        LocationBuilder.Export("annapolis",pack);
        BakePedestrians.Bake();BakePedestrians.Frederick();
        AssetDatabase.SaveAssets();WindowsBuild();
    }
    public static void WindowsBuild()
    {
        if(!CityFleet.Current.host||CityFleet.Current.aircraft==null||CityFleet.Current.aircraft.Length<CityAircraft.Helicopter)FleetMeshBaker.Bake();
        HelicopterBaker.Ensure(CityFleet.Current);
        BakeCityAssets.EnsureBladeGaits();
        LimbCutBaker.Bake();
        var path=System.Environment.GetEnvironmentVariable("BOROUGH_BUILD_PATH");
        if(string.IsNullOrEmpty(path))path=Path.GetFullPath("Build/Windows/Borough Drive.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var report=BuildPipeline.BuildPlayer(new[]{ScenePath},path,BuildTarget.StandaloneWindows64,BuildOptions.CompressWithLz4HC);
        if(report.summary.result!=BuildResult.Succeeded)throw new System.Exception("Player build "+report.summary.result+" with "+report.summary.totalErrors+" errors.");
        Debug.Log("BOROUGH_BUILD_OK "+report.summary.outputPath);
    }
}


