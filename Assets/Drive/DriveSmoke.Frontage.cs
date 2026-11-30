using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public partial class DriveSmoke {
    [Serializable] sealed class FrontageCheckSpec {
        public Vector3 start,end,target;
        public int frames;
    }
    IEnumerator FrontageCheck(DistrictSession session) {
        if(WorldWalkCheck.Enabled(folder)){yield return WorldWalkCheck.Run(session,folder);yield break;}
        if(ParkingRouteCheck.Enabled(folder)){yield return ParkingRouteCheck.Run(session,folder);yield break;}
        var spec=JsonUtility.FromJson<FrontageCheckSpec>(File.ReadAllText(Path.Combine(folder,"frontage-check.json")));
        Vector3 Ground(Vector3 v)=>v+Vector3.up*session.Map.ground.Height(v.x,v.z);
        var cam=session.lens;
        var eye=Ground(spec.start);
        var target=Ground(spec.target);
        if(spec.frames>0) {
            var clip=Directory.CreateDirectory(Path.Combine(folder,"Pass"));
            for(int i=0;i<Mathf.Clamp(spec.frames,2,180);i++){
                var pos=Ground(Vector3.Lerp(spec.start,spec.end,i/(float)(spec.frames-1)));
                Capture(cam,pos,target,Path.Combine(clip.FullName,i.ToString("D3")+".jpg"));
                yield return null;
            }
        }
        var sun=RenderSettings.sun;
        if(!sun)foreach(var light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if(light.type==LightType.Directional && light.enabled){sun=light;break;}
        if(sun){
            var rotation=sun.transform.rotation;
            try{
                var ray=target-eye;ray.y=0;
                foreach(var side in new[]{1,-1}){
                    sun.transform.rotation=Quaternion.LookRotation(ray.normalized*side+Vector3.down*.65f);
                    yield return null;
                    Photograph(cam,eye,target,side==1?"Raking sun":"Open shade");
                }
            }finally{sun.transform.rotation=rotation;}
        }
        int sync=QualitySettings.vSyncCount, cap=Application.targetFrameRate;
        var rt=RenderTexture.GetTemporary(1600,900,24,RenderTextureFormat.ARGB32);
        var pixel=new Texture2D(1,1,TextureFormat.RGB24,false);
        var oldTarget=cam.targetTexture;
        var timings=new List<float>();
        var pose=cam.transform;
        var rot=pose.rotation;var pos0=pose.position;
        try{
            QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;
            for(int i=0;i<120;i++){
                yield return null;
                if(i>=20)timings.Add(Time.unscaledDeltaTime*1000);
                var active=RenderTexture.active;
                pose.SetPositionAndRotation(eye,Quaternion.LookRotation(target-eye));
                cam.targetTexture=rt;cam.Render();RenderTexture.active=rt;
                pixel.ReadPixels(new Rect(800,450,1,1),0,0,false);
                RenderTexture.active=active;cam.targetTexture=oldTarget;
            }
        }finally{
            cam.targetTexture=oldTarget;pose.SetPositionAndRotation(pos0,rot);
            QualitySettings.vSyncCount=sync;Application.targetFrameRate=cap;
            Destroy(pixel);RenderTexture.ReleaseTemporary(rt);
        }
        timings.Sort();
        File.WriteAllText(Path.Combine(folder,"frame-time.txt"),FormattableString.Invariant(
            $"100 frames, 1600 x 900, uncapped player frame with offscreen camera render and pixel readback. Median {timings[49]:F2} ms, p95 {timings[94]:F2} ms."));
    }
}

