using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class DriveTitle
{
    Process previewProcess;
    Texture2D boundaryMap;
    string previewDirectory,previewError;
    bool reviewing;
    internal bool BoundaryReady=>reviewing&&boundaryMap;
    void StartPreview(Request request){
        ClearPreview();
        reviewing=true;
        try{
            previewDirectory=Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,"Area preview",Guid.NewGuid().ToString("N"))).FullName;
            string config=Path.Combine(previewDirectory,"request.json");
            File.WriteAllText(config,JsonUtility.ToJson(request));
            string tools=ToolFolder();
            previewProcess=Process.Start(new ProcessStartInfo(Path.Combine(tools,"Runtime","python.exe"),
                "-B -X utf8 \""+Path.Combine(tools,"MapSource","area_preview.py")+"\" \""+config+"\""){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true});
        }catch(Exception e){previewError=e.Message;}
    }
    void ClearPreview(){
        if(previewProcess!=null){
            try{if(!previewProcess.HasExited){previewProcess.Kill();previewProcess.WaitForExit(1500);}}
            catch(InvalidOperationException){}
            previewProcess.Dispose();previewProcess=null;
        }
        if(boundaryMap)Destroy(boundaryMap);
        boundaryMap=null;reviewing=false;previewError=null;
        if(previewDirectory==null)return;
        try{Directory.Delete(previewDirectory,true);}catch(IOException e){UnityEngine.Debug.LogWarning(e.Message);}
        previewDirectory=null;
    }
    void UpdatePreview(){
        if(previewProcess!=null&&previewProcess.HasExited){
            try{
                if(previewProcess.ExitCode!=0){
                    var detail=Path.Combine(previewDirectory,"preview-error.txt");
                    previewError=File.Exists(detail)?File.ReadAllText(detail):"Map service unavailable.";
                }else{
                    var image=new Texture2D(2,2,TextureFormat.RGB24,false);
                    if(image.LoadImage(File.ReadAllBytes(Path.Combine(previewDirectory,"preview.png"))))boundaryMap=image;
                    else{Destroy(image);previewError="The map image could not be read.";}
                }
            }catch(Exception e){previewError=e.Message;}
            previewProcess.Dispose();previewProcess=null;
        }
        var k=Keyboard.current;var pad=Gamepad.current;
        if(k?.escapeKey.wasPressedThisFrame==true){ClearPreview();return;}
        if(BoundaryReady&&(k?.enterKey.wasPressedThisFrame==true))Generate();
    }
    void DrawBoundary(float x,float y){
        Label(new Rect(x,y+8,611,52),"REVIEW BOUNDARY",42,Cream,true);
        Label(new Rect(x,y+62,611,35),areaName+"  \u00b7  "+regionName,22,GlassPanel.Gold);
        var map=new Rect(x,y+110,611,325);
        if(boundaryMap)GUI.DrawTexture(map,boundaryMap,ScaleMode.ScaleToFit);
        else GUI.Label(map,previewError??"Loading mapped streets and the selected boundary\u2026",bodyStyle);
        Label(new Rect(x,y+441,611,30),wholeTown?"Town boundary \u00b7 gold outline marks the detailed core":"Boundary \u00b7 "+width+" \u00d7 "+depth+" m   \u00b7   North up",18,Cream);
        Label(new Rect(x,y+470,611,22),"\u00a9 OpenStreetMap contributors",15,GlassPanel.Seafoam);
        if(BoundaryReady&&FormButton(new Rect(x,y+515,230,45),editing==null?"Generate area":"Rerender area",buttonStyle))Generate();
        if(previewError!=null&&FormButton(new Rect(x,y+515,230,45),"Retry map",buttonStyle)){ClearPreview();Generate();}
        if(FormButton(new Rect(x+250,y+515,210,45),"Adjust area",buttonStyle))ClearPreview();
    }
}
