using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public partial class DriveSmoke
{
    IEnumerator AmbienceCheck(DistrictSession s){
        var sound=s.GetComponent<DistrictAmbience>();
        var kit=CityAssetSet.Current;
        var wind=sound.transform.Find("District wind").GetComponent<AudioSource>();
        var chatter=sound.transform.Find("Public places").GetComponent<AudioSource>();
        var water=sound.transform.Find("Water's edge").GetComponent<AudioSource>();
        var wildlife=sound.transform.Find("Birds and insects").GetComponent<AudioSource>();
        var report=new List<string>();
        bool passed=true;
        void Check(bool ok,string message){report.Add((ok?"PASS ":"FAIL ")+message);passed&=ok;}
        void Move(Vector2 at){
            var p=new Vector3(at.x,s.Map.ground.Height(at.x,at.y)+1,at.y);
            s.Car.Body.position=p;s.Car.transform.position=p;
            Physics.SyncTransforms();
        }
        s.Car.Body.isKinematic=true;
        DriveSound.Set(DriveSound.Bus.Master,10,false);DriveSound.Set(DriveSound.Bus.Water,10,false);DriveSound.Set(DriveSound.Bus.Ambience,10,false);
        yield return new WaitForSecondsRealtime(1.5f);
        var samples=new float[1024];
        float peak=0;
        for(int i=0;i<18;i++){
            wind.GetOutputData(samples,0);
            foreach(var n in samples)peak=Mathf.Max(peak,Mathf.Abs(n));
            yield return null;
        }
        Check(wind.isPlaying&&peak>0,$"{s.Location.id} wind {wind.clip.name} gain {wind.volume:F4} signal {peak:F6}");
        Check(chatter.clip==kit.publicChatter&&water.clip==kit.nearbyWater&&kit.birdCalls.Length==4&&kit.cricketCalls.Length==3,"Pack clips loaded");
        if(s.Map.shopSigns is {Length:>0}){
            var shop=s.Map.shopSigns[0];Move(new Vector2(shop.x,shop.z));
            yield return new WaitForSecondsRealtime(1.6f);
            Check(chatter.volume>.008f,$"Shop chatter gain {chatter.volume:F4}");
        }
        Vector2? waterAt=null,greenAt=null;
        if(s.Map.treeLocations is {Length:>0}){
            var t=Array.Find(s.Map.treeLocations,t=>Mathf.Abs(t.x)<s.Map.halfX&&Mathf.Abs(t.z)<s.Map.halfZ);
            if(t!=null)greenAt=new Vector2(t.x,t.z);
        }
        foreach(var filter in s.Furniture.GetComponentsInChildren<MeshFilter>()){
            bool wet=filter.name.StartsWith("Mapped water [");
            if(wet&&waterAt.HasValue||!wet&&(greenAt.HasValue||!filter.name.StartsWith("Gardens [")))continue;
            if(!filter.sharedMesh||!filter.sharedMesh.isReadable)continue;
            foreach(var point in filter.sharedMesh.vertices){
                if(Mathf.Abs(point.x)>s.Map.halfX||Mathf.Abs(point.z)>s.Map.halfZ)continue;
                if(wet)waterAt=new Vector2(point.x,point.z);else greenAt=new Vector2(point.x,point.z);
                break;
            }
            if(waterAt.HasValue&&greenAt.HasValue)break;
        }
        if(!waterAt.HasValue&&s.Map.streetObjects!=null){
            var fountain=Array.Find(s.Map.streetObjects,o=>o.kind=="fountain");
            if(fountain!=null)waterAt=new Vector2(fountain.x,fountain.z);
        }
        if(waterAt.HasValue){
            Move(waterAt.Value);yield return new WaitForSecondsRealtime(1.5f);
            Check(water.isPlaying&&water.volume>.08f,$"Mapped water gain {water.volume:F4}");
            var high=s.Car.Body.position+Vector3.up*20;s.Car.Body.position=high;s.Car.transform.position=high;
            yield return new WaitForSecondsRealtime(.55f);
            Check(!water.isPlaying&&water.volume==0,"Water stops above its audible radius");
        }
        if(greenAt.HasValue){
            Move(greenAt.Value);
            foreach(bool night in new[]{false,true}){
                s.Extras.SetNight(night);float end=Time.realtimeSinceStartup+32;
                var pool=night?kit.cricketCalls:kit.birdCalls;
                bool heard=false;
                while(Time.realtimeSinceStartup<end&&!heard){
                    heard=wildlife.isPlaying&&wildlife.volume>0&&Array.IndexOf(pool,wildlife.clip)>=0;
                    yield return null;
                }
                Check(heard,night?"Night cricket call on mapped greenery":"Day bird call on mapped greenery");
            }
        }
        Move(new Vector2(s.Map.WorldX+250,s.Map.WorldZ+250));
        yield return new WaitForSecondsRealtime(3);
        Check(chatter.volume<.001f&&water.volume==0&&!water.isPlaying&&wildlife.volume==0,"Local sounds fade outside their features");
        DriveSound.Set(DriveSound.Bus.Ambience,7,false);
        yield return new WaitForSecondsRealtime(2);
        Check(wind.outputAudioMixerGroup.audioMixer.GetFloat("AmbienceVolume",out float db)&&db< -6&&db> -7,"Ambience slider changes the mixer");
        DriveSound.Set(DriveSound.Bus.Ambience,0,false);yield return null;
        Check(wind.volume==0&&chatter.volume==0&&water.volume==0&&wildlife.volume==0,"Off mutes every pack layer");
        Check(water.outputAudioMixerGroup.name=="Water"&&wind.outputAudioMixerGroup.name=="Ambience","Water and environment are independently routed");
        foreach(var bus in (DriveSound.Bus[])Enum.GetValues(typeof(DriveSound.Bus))){
            DriveSound.Set(bus,5,false);
            if(bus==DriveSound.Bus.Master)Check(Mathf.Abs(AudioListener.volume-.25f)<.001f,"Master slider gain");
            else Check(wind.outputAudioMixerGroup.audioMixer.GetFloat(bus+"Volume",out float gain)&&Mathf.Abs(gain+12.041f)<.1f,bus+" slider gain");
            DriveSound.Set(bus,10,false);
        }
        s.Car.Pause(true);s.Extras.SetNight(true);
        var lights=s.Extras.GetComponentsInChildren<Light>();
        var lamp=Array.Find(lights,l=>l.name=="Streetlight pool");
        if(lamp){
            foreach(float distance in new[]{100f,200f,260f,200f,100f}){
                s.lens.transform.position=lamp.transform.position+Vector3.right*distance;
                yield return new WaitForSecondsRealtime(.28f);
                float expected=distance==100?2.1f:distance==200?1.05f:0;
                Check(Mathf.Abs(lamp.intensity-expected)<.03f && lamp.enabled==(distance<250),"Lamp at "+distance+" m, intensity "+lamp.intensity.ToString("F2"));
            }
            var table=Shader.GetGlobalTexture("_BDBulbs") as Texture2D;
            Check(table&&Mathf.Abs(table.GetPixel(1,0).a-1)<.01f,"Street shader receives full-strength lamp at 100 m");
        }
        var keyboard=UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
        yield return null;yield return null;
        for(int i=0;i<6;i++){
            UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard,new UnityEngine.InputSystem.LowLevel.KeyboardState(UnityEngine.InputSystem.Key.Tab));yield return null;
            UnityEngine.InputSystem.InputSystem.QueueStateEvent(keyboard,new UnityEngine.InputSystem.LowLevel.KeyboardState());yield return null;
        }
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Sound settings.png"));
        yield return new WaitForEndOfFrame();yield return null;
        File.WriteAllLines(Path.Combine(folder,"ambience-result.txt"),report);
        Application.Quit(passed?0:9);
    }
}
