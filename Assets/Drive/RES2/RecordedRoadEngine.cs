using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Borough.Audio
{
    // RES2 Lite recordings. Model rows follow the saved road IDs, with the patrol last.
    // The road rig owns its sources. Clips from the bank are shared across the district.
    public sealed class RecordedRoadEngine
    {
        sealed class Voice
        {
            public readonly string[] keys=new string[6];
            public readonly float idle,low,high,pitch,body,intake;
            public Voice(string row){
                var fields=row.Split('\t');
                if(fields.Length!=13)throw new InvalidDataException("Invalid RES2 voice "+fields[0]);
                Array.Copy(fields,1,keys,0,6);
                float Read(int i)=>float.Parse(fields[i],CultureInfo.InvariantCulture);
                idle=Read(7);low=Read(8);high=Read(9);pitch=Read(10);body=Read(11);intake=Read(12);
            }
        }

        static class Bank
        {
            static ZipArchive archive;
            static Voice[] voices;
            static readonly Dictionary<string,AudioClip> clips=new Dictionary<string,AudioClip>();
            public static Voice Get(int row){
                if(archive==null){
                    var bytes=File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath,"Audio","RES2.bank"));
                    var index=new List<Voice>(18);
                    var opened=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
                    try{
                        using(var reader=new StreamReader(opened.GetEntry("voices.tsv").Open())){
                            string line;
                            while((line=reader.ReadLine())!=null)if(line.Length>0)index.Add(new Voice(line));
                        }
                        if(index.Count!=18)throw new InvalidDataException("Nine RES2 exterior/interior pairs required");
                        voices=index.ToArray();archive=opened;
                    }catch{opened.Dispose();throw;}
                }
                return voices[row];
            }
            public static AudioClip Clip(string key){
                if(clips.TryGetValue(key,out var clip)&&clip)return clip;
                using(var reader=new BinaryReader(archive.GetEntry(key).Open())){
                    int rate=reader.ReadInt32(),count=reader.ReadInt32();
                    var bytes=reader.ReadBytes(checked(count*2));
                    if(bytes.Length!=count*2)throw new EndOfStreamException(key);
                    var pcm=new short[count];Buffer.BlockCopy(bytes,0,pcm,0,bytes.Length);
                    var samples=new float[count];
                    for(int i=0;i<count;i++)samples[i]=pcm[i]/32768f;
                    clip=AudioClip.Create("RES2 "+key,count,1,rate,false);
                    if(!clip.SetData(samples,0))throw new InvalidDataException(key);
                    clips[key]=clip;return clip;
                }
            }
        }

        static readonly float[] Ratios={3.4f,2.3f,1.64f,1.27f,1.02f};
        readonly AudioSource[] sources=new AudioSource[6];
        Voice current;
        int row=-1;
        float rpm,power,lastSpeed,level;
        RecordedRoadEngine(AudioSource[] original,AudioLowPassFilter[] filters){
            Array.Copy(original,sources,3);
            foreach(var filter in filters)filter.enabled=false; // Interior perspective has its own recordings.
            for(int i=3;i<sources.Length;i++){
                var layer=new GameObject("RES2 road layer "+(i+1));
                layer.transform.SetParent(original[0].transform.parent,false);
                var s=layer.AddComponent<AudioSource>();s.playOnAwake=false;s.loop=true;
                s.outputAudioMixerGroup=original[0].outputAudioMixerGroup;
                s.spatialBlend=1;s.rolloffMode=AudioRolloffMode.Logarithmic;
                s.velocityUpdateMode=AudioVelocityUpdateMode.Dynamic;s.volume=0;sources[i]=s;
            }
            foreach(var s in sources){s.minDistance=6;s.maxDistance=75;}
        }
        public static float Mix(ref RecordedRoadEngine engine,AudioSource[] original,AudioLowPassFilter[] filters,
            int model,float speed,float pedal,bool running,bool cabin,bool driver,float gain,int gear){
            if(engine==null){
                if(!running||gain<=0)return 0;
                engine=new RecordedRoadEngine(original,filters);
            }
            return engine.Update(model,speed,pedal,running,cabin,driver,gain,gear);
        }
        float Update(int model,float speed,float pedal,bool running,bool cabin,bool driver,float gain,int gear){
            int requested=model*2+(cabin?1:0);
            float dt=Time.deltaTime;
            if(requested!=row){
                if(level>0){
                    float next=Mathf.MoveTowards(level,0,dt*15);
                    foreach(var s in sources)s.volume*=next/level;
                    level=next;
                    if(level>0)return rpm;
                }
                if(!running||gain<=0){Silence();return rpm;}
                current=Bank.Get(requested);
                for(int i=0;i<sources.Length;i++){
                    var s=sources[i];s.Stop();s.volume=0;s.clip=Bank.Clip(current.keys[i]);
                }
                if(row<0||row/2!=model){rpm=current.idle;power=0;}
                row=requested;lastSpeed=speed;
            }
            level=Mathf.MoveTowards(level,running?gain:0,dt*3.5f);
            if(level<=0){Silence();return rpm;}
            if(pedal<0)pedal=Mathf.Clamp01(speed*.011f+(speed-lastSpeed)/Mathf.Max(.001f,dt)*.19f);
            lastSpeed=speed;
            power=Mathf.MoveTowards(power,pedal,dt*(pedal>power?4:6));
            float desired=current.idle+current.low*(speed*Ratios[gear-1]*.044f+power*.32f);
            rpm=Mathf.MoveTowards(rpm,Mathf.Min(desired,current.high*1.36f),dt*current.low*2);
            float revolutions=Mathf.SmoothStep(0,1,Mathf.InverseLerp(current.idle,current.low*.95f,rpm));
            float high=Mathf.SmoothStep(0,1,Mathf.InverseLerp(current.low*.90f,current.high*1.04f,rpm));
            float pull=Mathf.SmoothStep(0,1,power);
            float bed=revolutions*(cabin?.86f:1);
            float off=(1-pull)*bed*current.body;
            float on=pull*bed*(current.body+.18f);
            float lowPitch=rpm/current.low,highPitch=rpm/current.high;
            Layer(0,rpm/current.idle,(1-revolutions)*.39f,driver);
            Layer(1,lowPitch,off*(1-high),driver);
            Layer(2,lowPitch,on*(1-high),driver);
            Layer(3,highPitch,off*high,driver);
            Layer(4,highPitch,on*high,driver);
            Layer(5,Mathf.Lerp(.69f,1.13f,high),current.intake*.42f*pull*bed*Mathf.Lerp(.18f,1,high),driver);
            return rpm;
        }
        void Layer(int i,float pitch,float amount,bool driver){
            var s=sources[i];s.priority=driver?65:148;s.dopplerLevel=driver?0:.85f;
            s.pitch=Mathf.Clamp(pitch*current.pitch,.48f,2.1f);
            s.volume=amount*level;
            if(s.volume<.001f){if(s.isPlaying)s.Stop();return;}
            if(!s.isPlaying&&!AudioListener.pause)s.Play();
        }
        void Silence(){
            foreach(var s in sources)if(s){s.volume=0;if(s.isPlaying)s.Stop();}
            level=power=lastSpeed=0;if(current!=null)rpm=current.idle;
        }
        public static void Stop(RecordedRoadEngine engine){if(engine!=null)engine.Silence();}
    }
}

