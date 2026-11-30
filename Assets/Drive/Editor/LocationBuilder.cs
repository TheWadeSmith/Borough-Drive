using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public sealed class LocationBuilder : EditorWindow
{
    [Serializable] class Settings {
        public string id="my-district",name="My district",region="";
        public double latitude=39.414176,longitude=-77.4109832;
        public int width=720,depth=620,perZone=40;
    }
    Settings settings=new();
    Process job;
    string log="",output,activeId;
    readonly StringBuilder messages=new();
    [MenuItem("Borough Drive/Location Builder")]
    static void Open(){GetWindow<LocationBuilder>("Location Builder");}
    void OnGUI(){
        EditorGUILayout.LabelField("Create a driving district",EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("Choose a public intersection in the U.S. or England and include a complete street block. The builder uses OpenStreetMap with USGS or Environment Agency terrain.",MessageType.Info);
        using(new EditorGUI.DisabledScope(job!=null)){
            settings.name=EditorGUILayout.TextField("Location name",settings.name);
            settings.id=EditorGUILayout.TextField("Pack ID",settings.id);
            settings.region=EditorGUILayout.TextField("City / region",settings.region);
            settings.latitude=EditorGUILayout.DoubleField("Latitude",settings.latitude);
            settings.longitude=EditorGUILayout.DoubleField("Longitude",settings.longitude);
            settings.width=EditorGUILayout.IntSlider("East–west metres",settings.width,240,1500);
            settings.depth=EditorGUILayout.IntSlider("North–south metres",settings.depth,240,1500);
            settings.perZone=EditorGUILayout.IntSlider("People per zone",settings.perZone,1,100);
            if(GUILayout.Button("Bake and export Windows location"))StartBake();
        }
        if(!string.IsNullOrEmpty(log))EditorGUILayout.HelpBox(log,MessageType.None);
        if(job!=null)EditorGUILayout.LabelField("Baking geographic data…");
        if(!string.IsNullOrEmpty(output)&&File.Exists(output)&&GUILayout.Button("Show exported location"))EditorUtility.RevealInFinder(output);
    }
    void StartBake(){
        if(!Regex.IsMatch(settings.id,@"^[a-z][a-z0-9-]{1,47}$")||settings.id=="manhattan"||settings.id=="frederick"||string.IsNullOrWhiteSpace(settings.name)){
            log="Use a unique lowercase pack ID and a display name.";return;
        }
        var folder=EditorUtility.OpenFolderPanel("Export location pack",Directory.GetParent(Application.dataPath).FullName,"");if(string.IsNullOrEmpty(folder))return;
        activeId=settings.id;output=Path.Combine(folder,activeId+".boroughmap");
        if(File.Exists(output)&&!EditorUtility.DisplayDialog("Replace location?",output,"Replace","Cancel"))return;
        string root=Directory.GetParent(Application.dataPath).FullName;
        string cfg=Path.Combine(root,"Library","location-builder-input.json");
        File.WriteAllText(cfg,JsonUtility.ToJson(settings,true));
        messages.Clear();log="Preparing map baker…";
        var start=new ProcessStartInfo{FileName="python",Arguments="-u MapSource/run_location_builder.py \""+cfg+"\"",WorkingDirectory=root,
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        start.EnvironmentVariables["PYTHONUTF8"]="1";
        try{
            job=new Process{StartInfo=start};
            DataReceivedEventHandler line=(s,e)=>{if(e.Data!=null)lock(messages)messages.AppendLine(e.Data);};
            job.OutputDataReceived+=line;job.ErrorDataReceived+=line;job.Start();job.BeginOutputReadLine();job.BeginErrorReadLine();EditorApplication.update+=Poll;
        }catch(Exception e){job?.Dispose();job=null;log="Could not launch Python 3. "+e.Message;}
    }
    void Poll(){
        if(job==null)return;
        string text;lock(messages)text=messages.ToString();if(text.Length>0)log=text.Substring(Math.Max(0,text.Length-1100));
        Repaint();if(!job.HasExited)return;
        job.WaitForExit();int code=job.ExitCode;job.Dispose();job=null;EditorApplication.update-=Poll;
        lock(messages)File.WriteAllText("Library/LocationBuilder.log",messages.ToString());
        if(code!=0){log+="\nSee Library/LocationBuilder.log for details.";return;}
        try{Export(activeId,output);log="Exported "+activeId+".boroughmap. Put it in Locations beside the game executable on each PC.";}
        catch(Exception ex){log=ex.Message;UnityEngine.Debug.LogException(ex);}
        Repaint();
    }
    public static void Export(string id,string path){
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        string root="Assets/LocationSources/"+id+"/";
        BakePedestrians.BakeAt("MapSource/Locations/"+id+"/Walks.bytes",root+"WalkingDistrict.asset",id,false);
        string[] names={"location","district","streets","walkingdistrict","trafficroutes","districtmap","streetblades","streetbladelayout","storefronts","buildingplaques","civicsigns"};
        string[] files={"location.json","District.borough","Streets.json","WalkingDistrict.asset","TrafficRoutes.json","DistrictMap.png","StreetBlades.png","StreetBladeLayout.json","Storefronts.png","BuildingPlaques.png","CivicSigns.png"};
        if(File.Exists(root+"FacadePhotos.png")){
            Array.Resize(ref names,names.Length+1);names[names.Length-1]="facadephotos";
            Array.Resize(ref files,files.Length+1);files[files.Length-1]="FacadePhotos.png";
        }
        if(File.Exists(root+"DistrictTitle.jpg")){
            Array.Resize(ref names,names.Length+1);names[names.Length-1]="districttitle";
            Array.Resize(ref files,files.Length+1);files[files.Length-1]="DistrictTitle.jpg";
        }
        for(int i=0;i<files.Length;i++)files[i]=root+files[i];
        string stage=Path.GetFullPath("Library/LocationExports/"+id);Directory.CreateDirectory(stage);
        string filename=id+".boroughmap";
        var bundle=new AssetBundleBuild{assetBundleName=filename,assetNames=files,addressableNames=names};
        if(!BuildPipeline.BuildAssetBundles(stage,new[]{bundle},BuildAssetBundleOptions.ChunkBasedCompression,BuildTarget.StandaloneWindows64))
            throw new IOException("Unity could not build the location bundle.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.Copy(Path.Combine(stage,filename),path,true);
        string sources="MapSource/Locations/"+id+"/map-data.zip";
        if(File.Exists(sources))File.Copy(sources,Path.ChangeExtension(path,"map-data.zip"),true);
        UnityEngine.Debug.Log("LOCATION_EXPORT_OK "+path);
    }
}

