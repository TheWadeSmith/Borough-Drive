using UnityEngine;

// Sample just the area behind the open menu into a small, reusable texture.
public sealed class GlassPanel
{
    RenderTexture frost;
    Material blur;
    public Texture Backdrop=>frost;
    public void Capture(Texture scene,Rect area,float aspect,Vector2 panelSize,float radius,bool cover=false,float focusX=.5f){
        if(!scene)return;
        if(!blur){var shader=Resources.Load<Shader>("MenuFrost");if(!shader)return;blur=new Material(shader);}
        float ratio=scene.width/(float)scene.height;
        float sx=cover?Mathf.Min(1,aspect/ratio):1,sy=cover?Mathf.Min(1,ratio/aspect):1;
        var offset=new Vector2((1-sx)*focusX+area.x*sx,(.5f-.5f*sy)+(1-area.yMax)*sy);
        blur.SetVector("_Panel",new Vector4(panelSize.x,panelSize.y,radius,0));
        int w=Mathf.Clamp(Mathf.RoundToInt(panelSize.x*.5f),32,600);
        int h=Mathf.Clamp(Mathf.RoundToInt(panelSize.y*.5f),32,400);
        if(!frost||frost.width!=w||frost.height!=h){
            if(frost)Object.Destroy(frost);
            frost=new RenderTexture(w,h,0,RenderTextureFormat.ARGB32){name="Menu glass",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
        }
        var small=RenderTexture.GetTemporary(Mathf.Max(8,w/3),Mathf.Max(8,h/3),0,RenderTextureFormat.ARGB32);
        var horizontal=RenderTexture.GetTemporary(small.descriptor);
        var previousTarget=RenderTexture.active;
        try{
            small.filterMode=horizontal.filterMode=FilterMode.Bilinear;
            small.wrapMode=horizontal.wrapMode=TextureWrapMode.Clamp;
            Graphics.Blit(scene,small,new Vector2(area.width*sx,area.height*sy),offset);
            Graphics.Blit(small,horizontal,blur,0);
            Graphics.Blit(horizontal,frost,blur,1);
        }finally{RenderTexture.active=previousTarget;RenderTexture.ReleaseTemporary(horizontal);RenderTexture.ReleaseTemporary(small);}
    }
    public void Dispose(){if(frost)Object.Destroy(frost);if(blur)Object.Destroy(blur);}
    public static readonly Color Seafoam=new(.60f,.90f,.88f),Paper=new(.97f,.97f,.95f);
    public static readonly Color Harbor=new(.019f,.060f,.146f,.84f),Gold=new(1f,.799f,.49f),Edge=new(.64f,.81f,.92f,.43f);
    public static void Round(Rect rect,Color tint,float radius){
        GUI.DrawTexture(rect,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0,tint,0,radius);
    }
    public static void Draw(Rect rect,Texture backdrop,float radius=20){
        if(backdrop){
            GUI.DrawTexture(rect,backdrop,ScaleMode.StretchToFill,true);
            return;
        }
        Round(rect,Harbor,radius);
        GUI.DrawTexture(rect,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0,Edge,1,radius);
    }
    public static Rect Fraction(Rect r,float w,float h)=>new Rect(r.x/w,r.y/h,r.width/w,r.height/h);
}

