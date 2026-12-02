using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using Debug=UnityEngine.Debug;

sealed class AreaBuildJob : MonoBehaviour
{
    readonly ConcurrentQueue<string> output=new();
    Process worker;
    Task<(ProcessStartInfo Start,string CacheNote)> setup;
    Task<DriveLocation> verification;
    DriveLocation replacement;
    GeneratedArea prepared;
    DistrictSession session;
    string directory;
    bool cancelled;
    public AreaBuildProgress Progress {get;private set;}
    public DriveLocation Result {get;private set;}
    public string Name {get;private set;}
    public string Message {get;private set;}
    public bool Busy=>setup!=null||worker!=null||verification!=null;
    public bool Unread {get;private set;}
    public bool IsReplacing(DriveLocation area)=>Busy&&ReferenceEquals(replacement,area);
    public bool Rerender {get;private set;}
    public string RequestJson {get;private set;}
    public DriveLocation RequestTarget {get;private set;}
    public bool RequestReuseSources {get;private set;}
    public string RequestCacheRoot {get;private set;}

    public static AreaBuildJob For(DistrictSession owner){
        var job=owner.GetComponent<AreaBuildJob>();
        if(job)return job;
        job=owner.gameObject.AddComponent<AreaBuildJob>();
        job.session=owner;
        return job;
    }

    public void StartBuild(string tools,string request,DriveLocation edit,string name,bool quick,int width,int depth,
        bool town,bool localOnly,bool reuseSources,string reuseKey,string cacheRoot,string surveyFolder,Action<string> seed){
        if(Busy)throw new InvalidOperationException("An area is already building.");
        if(edit!=null)session.CheckSavedAreaMutation(edit);
        ReleaseUnusedPreparation();
        Result=null;Message="";Unread=false;Name=name;replacement=edit;Rerender=edit!=null;cancelled=false;
        RequestJson=request;RequestTarget=edit;RequestReuseSources=reuseSources;RequestCacheRoot=cacheRoot;
        Progress=new AreaBuildProgress(quick,width,depth,town);
        if(edit==null&&reuseSources&&LocationCatalog.FindSavedRequest(reuseKey) is DriveLocation cached){
            Complete(cached,"Opened the matching saved area.",false);
            return;
        }

        string userFolder=LocationCatalog.UserFolder,gameFolder=LocationCatalog.Folder;
        directory=Path.Combine(userFolder,".building",Guid.NewGuid().ToString("N"));
        string stage=directory;
        setup=Task.Run(()=>{
            string exe=Path.Combine(tools,"Runtime","python.exe");
            if(!File.Exists(exe))throw new FileNotFoundException("AreaBuilder is missing. Extract the full Windows game ZIP.");
            Directory.CreateDirectory(stage);
            string config=Path.Combine(stage,"request.json");
            File.WriteAllText(config,request);
            seed?.Invoke(stage);
            var start=new ProcessStartInfo(exe,"-B -X utf8 -u \""+Path.Combine(tools,"MapSource","create_location.py")+"\" \""+config+"\""){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
            start.EnvironmentVariables["BOROUGH_AREA_JOB"]=stage;
            start.EnvironmentVariables["BOROUGH_SURVEY_PHOTOS"]=surveyFolder;
            start.EnvironmentVariables["BOROUGH_PHOTO_SOURCES"]=localOnly?"local":"all";
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if(string.IsNullOrEmpty(start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"])){
                string key=Environment.GetEnvironmentVariable("MAPILLARY_ACCESS_TOKEN",EnvironmentVariableTarget.User);
                if(!string.IsNullOrEmpty(key))start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"]=key;
            }
#endif
            return (start,AreaSourceCache.Configure(start,cacheRoot,reuseSources,userFolder,gameFolder));
        });
    }

    void StartWorker(ProcessStartInfo start){
        bool started=false;
        try{
            worker=new Process{StartInfo=start};
            worker.OutputDataReceived+=Receive;worker.ErrorDataReceived+=Receive;
            started=worker.Start();
            if(!started)throw new IOException("Could not start the area builder.");
            worker.BeginOutputReadLine();worker.BeginErrorReadLine();
        }catch(Exception error){
            if(started){
                cancelled=true;Message=error.Message;
                StopWorker();
                return;
            }
            DisposeWorker();
            Fail(error.Message);
        }
    }

    void Receive(object sender,DataReceivedEventArgs args){
        if(ReferenceEquals(worker,sender)&&!string.IsNullOrWhiteSpace(args.Data))output.Enqueue(args.Data.Trim());
    }

    void DrainOutput(){
        while(output.TryDequeue(out var line))Progress.Receive(line);
    }

    public void Cancel(){
        if(!Busy||cancelled)return;
        cancelled=true;
        Message="Area build cancelled.";
        Progress.Advance(Progress.Percent,"Cancelling area build");
        if(worker!=null)StopWorker();
    }

    bool StopWorker(){
        try{if(!worker.HasExited)worker.Kill();return true;}
        catch(InvalidOperationException){return true;}
        catch(System.ComponentModel.Win32Exception error){Debug.LogWarning("Could not stop area worker · "+error.Message);return false;}
    }

    void DisposeWorker(){
        worker?.Dispose();worker=null;
        while(output.TryDequeue(out _)){}
    }

    void Update(){
        if(!Busy){
            if(session.Ready)ReleaseUnusedPreparation();
            return;
        }
        DrainOutput();
        try{
            if(setup!=null){
                if(!setup.IsCompleted)return;
                var ready=setup;
                setup=null;
                if(cancelled){
                    if(ready.IsFaulted)_=ready.Exception;
                    Fail(Message);
                    return;
                }
                var (start,note)=ready.GetAwaiter().GetResult();
                if(note!=null)Progress.Receive("BD_ACTIVITY\t"+note);
                StartWorker(start);
                return;
            }
            if(worker!=null){
                if(!worker.HasExited)return;
                worker.WaitForExit();
                int code=worker.ExitCode;
                DrainOutput();
                DisposeWorker();
                if(cancelled){Fail(Message);return;}
                if(code!=0){Fail(Progress.Diagnostic??"Area builder exited with code "+code);return;}
                Progress.Advance(99,"Verifying the area package");
                string path=Path.Combine(directory,"ready.borougharea");
                verification=Task.Run(()=>LocationCatalog.ReadArea(path,LocationCatalog.AreaDigest(path)));
                return;
            }
            if(!verification.IsCompleted)return;
            if(cancelled){
                if(verification.IsFaulted)_=verification.Exception;
                verification=null;Fail(Message);return;
            }
            // Preserve the previous package until its replacement can safely be
            // prepared on the title screen or with driving paused.
            if(!verification.IsFaulted&&replacement!=null&&(session.Loading||session.Ready&&!session.Car.Paused)){
                Progress.Advance(99,"Pause to finish verifying the rerender");
                return;
            }
            var pending=verification.GetAwaiter().GetResult();
            verification=null;
            Publish(pending);
        }catch(Exception error){verification=null;Fail("Could not prepare this area · "+error.Message);}
    }

    void Publish(DriveLocation pending){
        try{
            if(replacement!=null)session.CheckSavedAreaMutation(replacement);
            // Gameplay only registers a new archive here. Build its Unity meshes
            // through the normal destination loader when the driver switches.
            if(replacement!=null||!session.Ready&&!session.Loading)pending.area.Prepare();
            LocationCatalog.PublishArea(pending,pending.area.path,replacement);
        }catch{
            pending.area.Release();
            throw;
        }
        if(replacement!=null)pending.area.Release();
        else if(!session.Ready&&!session.Loading)prepared=pending.area;
        Debug.Log("AREA_READY "+pending.id+" "+pending.area.path);
        string message=pending.name+" saved.";
        if(pending.surveyCoverage!=null&&pending.surveyCoverage.buildings>0)
            message+="\n"+pending.surveyCoverage.Summary;
        Complete(pending,message,true);
    }

    void Complete(DriveLocation result,string message,bool learn){
        Result=result;Message=message;Unread=true;Progress.End(true,message,learn);
        Clean(directory);directory=null;replacement=null;
    }

    void Fail(string message){
        Message=message;Unread=true;Progress.End(false,message);
        Clean(directory);directory=null;replacement=null;
    }

    public void Acknowledge()=>Unread=false;
    public void ForgetResult(DriveLocation area){
        if(!ReferenceEquals(Result,area))return;
        Result=null;Unread=false;
        if(ReferenceEquals(prepared,area.area))prepared=null;
    }
    void ReleaseUnusedPreparation(){
        if(prepared==null)return;
        if(!session||!session.Ready&&!session.Loading||!ReferenceEquals(session.Location.area,prepared))
            prepared.Release();
        prepared=null;
    }

    static void Clean(string path){
        try{if(path!=null&&Directory.Exists(path))Directory.Delete(path,true);}
        catch(IOException error){Debug.LogWarning("Could not clear area staging · "+error.Message);}
        catch(UnauthorizedAccessException error){Debug.LogWarning(error.Message);}
    }

    void OnDestroy(){
        ReleaseUnusedPreparation();
        if(worker!=null){
            if(StopWorker()){
                try{if(worker.WaitForExit(1500))Clean(directory);}
                catch(InvalidOperationException){Clean(directory);}
            }
            DisposeWorker();
        }else if(setup!=null||verification!=null){
            string path=directory;
            Task pending=(Task)setup??verification;
            _=pending.ContinueWith(task=>{
                if(task.IsFaulted)_=task.Exception;
                Clean(path);
            },TaskScheduler.Default);
        }else Clean(directory);
    }
}
