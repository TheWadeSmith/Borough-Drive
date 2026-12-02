using System;
using System.IO;
using UnityEngine;

// The opt-in evidence run records the player's mixed output from its listener.
public sealed class CareerCheckAudio : MonoBehaviour
{
    readonly object sync=new(); FileStream file;int frequency,channels;
    public void Open(string name){frequency=AudioSettings.outputSampleRate;lock(sync){file=File.Create(name);file.Write(new byte[44],0,44);}}
    bool silenceOutput;
    float finishAt;

    internal void OpenSilentCapture(string name,float seconds){
        frequency=AudioSettings.outputSampleRate;
        lock(sync){
            file=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            silenceOutput=true;file.Write(new byte[44],0,44);
        }
        finishAt=Time.unscaledTime+seconds;
    }
    void Update(){
        if(finishAt>0&&Time.unscaledTime>=finishAt){Finish();finishAt=0;}
    }
    byte[] samples=Array.Empty<byte>();
    void OnAudioFilterRead(float[] data,int count){
        lock(sync){
            if(file==null){
                if(silenceOutput)Array.Clear(data,0,data.Length);
                return;
            }
            channels=count;
            int size=data.Length*2;if(samples.Length<size)samples=new byte[size];
            for(int i=0;i<data.Length;i++){short v=(short)(Math.Max(-1f,Math.Min(1f,data[i]))*32767);
                samples[2*i]=(byte)v;samples[2*i+1]=(byte)(v>>8);}
            file.Write(samples,0,size);
            if(silenceOutput)Array.Clear(data,0,data.Length);
        }
    }
    public void Finish(){lock(sync){
        if(file==null)return;int bytes=(int)file.Length-44;file.Position=0;
        using(var w=new BinaryWriter(file)){w.Write(new[]{'R','I','F','F'});w.Write(bytes+36);w.Write(new[]{'W','A','V','E','f','m','t',' '});
            w.Write(16);w.Write((short)1);w.Write((short)Math.Max(channels,1));w.Write(frequency);w.Write(frequency*Math.Max(channels,1)*2);
            w.Write((short)(Math.Max(channels,1)*2));w.Write((short)16);w.Write(new[]{'d','a','t','a'});w.Write(bytes);}
        file=null;
    }}
    void OnDestroy()=>Finish();
}

