using System.Globalization;
using UnityEngine;

internal static class MenuTextFit
{
    // Measure with the same font, wrapping and padding that IMGUI will use to paint.
    static readonly GUIContent content=new GUIContent();
    public static void Draw(Rect rect,string value,GUIStyle style)
    {
        if(string.IsNullOrEmpty(value))return;
        style.richText=false;
        int size=style.fontSize;
        bool wrap=style.wordWrap;
        content.text=value;
        int minimum=Mathf.Min(size,14);
        if(!wrap&&style.CalcSize(content).x>rect.width&&rect.height>=size*2.4f)
            style.wordWrap=true;
        bool Fits()=>style.wordWrap?style.CalcHeight(content,rect.width)<=rect.height:
            style.CalcSize(content).x<=rect.width;
        while(style.fontSize>minimum&&!Fits())style.fontSize--;
        if(!Fits()){
            var starts=StringInfo.ParseCombiningCharacters(value);
            int low=0,high=starts.Length-1;
            while(low<high){
                int mid=(low+high+1)/2;
                content.text=value.Substring(0,starts[mid]).TrimEnd()+"…";
                if(Fits())low=mid;else high=mid-1;
            }
            content.text=value.Substring(0,starts[low]).TrimEnd()+"…";
        }
        GUI.Label(rect,content,style);
        style.fontSize=size;style.wordWrap=wrap;
    }
}
