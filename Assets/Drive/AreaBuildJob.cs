using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using Debug=UnityEngine.Debug;

sealed class AreaBuildJob : MonoBehaviour
{
    readonly ConcurrentQueue<string> output=new();
    Process worker;
    AreaWorkerJob workerJob;
    Task<(ProcessStartInfo Start,string CacheNote,string Request,string ReuseKey)> setup;
    Task<DriveLocation> verification;
    DriveLocation replacement;
    GeneratedArea prepared;
    DistrictSession session;
    string directory;
    bool cancelled;
    double sampledAt,cpuSeconds;
    public string WorkerCpu {get;private set;}
    public bool WorkerRunning=>worker!=null&&!cancelled;
    public string JobPhase{
        get{
            if(Progress.Failed)return "Build stopped";
            if(Progress.Finished)return "Saved and ready";
            if(cancelled)return "Cancelling";
            if(Progress.AwaitingSave)return "Waiting for you to pause";
            if(verification!=null)return verification.IsCompleted&&session.Loading?
                "Waiting for district travel":"Verifying the saved package";
            if(WorkerRunning)return "Area worker running";
            return "Preparing the area worker";
        }
    }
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
        bool town,bool localOnly,bool reuseSources,string cacheRoot,string surveyFolder,
        Func<string,(string Json,string ReuseKey)> selectRequest,Action<string> seed){
        if(Busy)throw new InvalidOperationException("An area is already building.");
        if(edit!=null)session.CheckSavedAreaMutation(edit);
        ReleaseUnusedPreparation();
        Result=null;Message="";Unread=false;Name=name;replacement=edit;Rerender=edit!=null;cancelled=false;
        RequestJson=request;RequestTarget=edit;RequestReuseSources=reuseSources;RequestCacheRoot=cacheRoot;
        Progress=new AreaBuildProgress(quick,width,depth,town);
        string userFolder=LocationCatalog.UserFolder,gameFolder=LocationCatalog.Folder;
        directory=Path.Combine(userFolder,".building",Guid.NewGuid().ToString("N"));
        string stage=directory;
        setup=Task.Run(()=>{
            string exe=Path.Combine(tools,"Runtime","python.exe");
            if(!File.Exists(exe))throw new FileNotFoundException("AreaBuilder is missing. Extract the full Windows game ZIP.");
            Directory.CreateDirectory(stage);
            string config=Path.Combine(stage,"request.json");
            string source=Path.Combine(tools,"MapSource");
            var start=new ProcessStartInfo(exe){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true};
            start.EnvironmentVariables["BOROUGH_AREA_JOB"]=stage;
            start.EnvironmentVariables["BOROUGH_SURVEY_PHOTOS"]=surveyFolder;
            start.EnvironmentVariables["BOROUGH_PHOTO_SOURCES"]=localOnly?"local":"all";
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if(string.IsNullOrEmpty(start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"])){
                string key=Environment.GetEnvironmentVariable("MAPILLARY_ACCESS_TOKEN",EnvironmentVariableTarget.User);
                if(!string.IsNullOrEmpty(key))start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"]=key;
            }
            foreach(string setting in new[]{"BOROUGH_REGIONAL_CATALOG","BOROUGH_REGIONAL_CATALOG_SHA256",
                "BOROUGH_AI","BOROUGH_AI_API_KEY","DEEPSEEK_API_KEY","BOROUGH_AI_BASE_URL","BOROUGH_AI_MODEL",
                "BOROUGH_AI_MAX_REQUESTS","BOROUGH_AI_CONCURRENCY"}){
                if(!string.IsNullOrEmpty(start.EnvironmentVariables[setting]))continue;
                string value=Environment.GetEnvironmentVariable(setting,EnvironmentVariableTarget.User);
                if(!string.IsNullOrEmpty(value))start.EnvironmentVariables[setting]=value;
            }
#endif
            string note=AreaSourceCache.Configure(start,cacheRoot,reuseSources,userFolder,gameFolder);
            string identity=SnapshotCatalog(start,source,stage);
            var (json,reuseKey)=selectRequest(identity);
            File.WriteAllText(config,json);
            seed?.Invoke(stage);
            start.Arguments="-B -X utf8 -u \""+Path.Combine(source,"create_location.py")+"\" \""+config+"\"";
            start.RedirectStandardOutput=true;
            start.RedirectStandardError=true;
            start.StandardOutputEncoding=System.Text.Encoding.UTF8;
            start.StandardErrorEncoding=System.Text.Encoding.UTF8;
            return (start,note,json,reuseKey);
        });
    }

    static string SnapshotCatalog(ProcessStartInfo start,string source,string stage){
        start.Arguments="-B -X utf8 \""+Path.Combine(source,"regional_catalog.py")+"\" snapshot \""+stage+"\"";
        using var probe=Process.Start(start);
        if(probe==null)throw new IOException("Could not check the regional asset catalog.");
        if(!probe.WaitForExit(10000)){
            probe.Kill();
            probe.WaitForExit(1500);
            throw new IOException("The regional asset catalog check timed out.");
        }
        string stamp=Path.Combine(stage,"regional-catalog-identity.txt");
        if(probe.ExitCode!=0){
            string diagnostic=Path.Combine(stage,"regional-catalog-error.txt");
            if(File.Exists(diagnostic)&&new FileInfo(diagnostic).Length is >0 and <=2048)
                throw new IOException(File.ReadAllText(diagnostic));
            throw new IOException("Could not check the regional asset catalog. Extract the full Windows game ZIP.");
        }
        if(!File.Exists(stamp)||new FileInfo(stamp).Length>100)
            throw new IOException("The regional asset catalog check did not return an identity.");
        string identity=File.ReadAllText(stamp);
        if(!Regex.IsMatch(identity,@"\A[0-9]{1,10}:[0-9a-f]{64}\z"))
            throw new IOException("The regional asset catalog check returned an invalid revision.");
        return identity;
    }

    void StartWorker(ProcessStartInfo start){
        bool started=false;
        try{
            worker=new Process{StartInfo=start};
            worker.OutputDataReceived+=Receive;worker.ErrorDataReceived+=Receive;
            started=worker.Start();
            if(!started)throw new IOException("Could not start the area builder.");
            workerJob=AreaWorkerJob.Contain(worker);
            worker.BeginOutputReadLine();worker.BeginErrorReadLine();
            ResetWorkerCpu();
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
        // Ending the job also ends the worker's generation pool.
        workerJob?.Terminate();
        try{if(!worker.HasExited)worker.Kill();return true;}
        catch(InvalidOperationException){return true;}
        catch(System.ComponentModel.Win32Exception error){Debug.LogWarning("Could not stop area worker · "+error.Message);return false;}
    }

    void ResetWorkerCpu(){
        sampledAt=-1;cpuSeconds=0;WorkerCpu=null;
    }
    void SampleWorkerCpu(){
        double now=Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        double span=now-sampledAt;
        if(sampledAt>=0&&span<2)return;
        try{
            worker.Refresh();
            double total=worker.TotalProcessorTime.TotalSeconds;
            if(sampledAt>=0&&total>=cpuSeconds){
                double spent=total-cpuSeconds;
                string activity=spent/span>=.025?"Active":"Low activity";
                WorkerCpu=FormattableString.Invariant($"{activity} · {spent:0.00} CPU s / {span:0.0} s");
            }else WorkerCpu=null;
            sampledAt=now;cpuSeconds=total;
        }catch(Exception e) when(e is InvalidOperationException||e is System.ComponentModel.Win32Exception||e is NotSupportedException){
            WorkerCpu="Sample unavailable";sampledAt=now;cpuSeconds=double.PositiveInfinity;
        }
    }
    void DisposeWorker(){
        worker?.Dispose();worker=null;
        workerJob?.Dispose();workerJob=null;
        ResetWorkerCpu();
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
                var (start,note,request,reuseKey)=ready.GetAwaiter().GetResult();
                RequestJson=request;
                if(note!=null)Progress.Note(note);
                if(replacement==null&&RequestReuseSources&&LocationCatalog.FindSavedRequest(reuseKey) is DriveLocation cached){
                    Complete(cached,"Opened the matching saved area.",false);
                    return;
                }
                StartWorker(start);
                return;
            }
            if(worker!=null){
                if(!worker.HasExited){SampleWorkerCpu();return;}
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
            if(!verification.IsFaulted&&replacement!=null){
                if(session.Loading)return;
                if(session.Ready&&!session.Car.Paused){
                    if(!Progress.AwaitingSave)Progress.Advance(99,AreaBuildProgress.PauseToSave);
                    return;
                }
                Progress.Advance(99,"Validating and saving the rerender");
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
        Result=result;Message=AreaBuildProgress.SafeText(message);Unread=true;Progress.End(true,Message,learn);
        Clean(directory);directory=null;replacement=null;
    }

    void Fail(string message){
        Message=AreaBuildProgress.SafeText(message);Unread=true;Progress.End(false,Message);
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
