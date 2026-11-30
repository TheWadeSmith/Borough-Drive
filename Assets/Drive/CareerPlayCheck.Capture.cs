using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class CareerPlayCheck
{
    float nextFrame,filmStart;int frame;bool recording;CareerCheckAudio mixed;
    void BeginFilm(){
        filmStart=Time.unscaledTime;var listener=FindAnyObjectByType<AudioListener>();
        if(listener){mixed=listener.gameObject.AddComponent<CareerCheckAudio>();mixed.Open(Path.Combine(dir,role+"-mix.wav"));}
        recording=true;
    }
    void LateUpdate(){
        if(!recording||Time.unscaledTime<nextFrame)return;
        nextFrame=Time.unscaledTime+.14f;
        var folder=Path.Combine(dir,role+"-frames");Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(dir,role+"-frame-times.txt"),(Time.unscaledTime-filmStart).ToString("F4",System.Globalization.CultureInfo.InvariantCulture)+Environment.NewLine);
        StartCoroutine(ScreenPhoto(Path.Combine(folder,(frame++).ToString("D5")+".jpg")));
    }
    IEnumerator ScreenPhoto(string path){
        yield return new WaitForEndOfFrame();
        var image=ScreenCapture.CaptureScreenshotAsTexture();
        try{File.WriteAllBytes(path,image.EncodeToJPG(90));}
        finally{Destroy(image);}
    }
}
