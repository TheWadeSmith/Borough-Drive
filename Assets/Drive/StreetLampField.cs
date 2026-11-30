using UnityEngine;

// Each world cell points at its four nearest bulbs. The shaded street chooses its lights independently of the camera.
internal sealed class StreetLampField
{
    const int Cell=12;
    readonly Texture2D grid,bulbs;
    readonly Color[] data=new Color[256];

    public StreetLampField(Vector2[] sites,DistrictGround ground){
        var lo=Vector2.zero;var hi=Vector2.zero;
        foreach(var p in sites){lo=Vector2.Min(lo,p);hi=Vector2.Max(hi,p);}
        lo-=Vector2.one*24;hi+=Vector2.one*24;
        int width=Mathf.CeilToInt((hi.x-lo.x)/Cell),height=Mathf.CeilToInt((hi.y-lo.y)/Cell);
        grid=Texture(width,height,TextureFormat.RGBA32);
        bulbs=Texture(256,1,TextureFormat.RGBAFloat);
        var cells=new Color32[width*height];
        var nearest=new int[4];var distances=new float[4];
        for(int j=0;j<sites.Length;j++){
            var p=sites[j];data[j+1]=new Color(p.x,ground.Height(p.x,p.y)+5.94f,p.y,0);
        }
        for(int z=0;z<height;z++)for(int x=0;x<width;x++){
            var p=lo+new Vector2(x+.5f,z+.5f)*Cell;
            for(int k=0;k<4;k++){nearest[k]=0;distances[k]=28*28;}
            for(int j=0;j<sites.Length;j++){
                float dist=(sites[j]-p).sqrMagnitude;
                if(dist>=distances[3])continue;
                int k=3;
                while(k>0&&dist<distances[k-1]){distances[k]=distances[k-1];nearest[k]=nearest[k-1];k--;}
                distances[k]=dist;nearest[k]=j+1;
            }
            cells[z*width+x]=new Color32((byte)nearest[0],(byte)nearest[1],(byte)nearest[2],(byte)nearest[3]);
        }
        grid.SetPixels32(cells);grid.Apply(false,true);
        bulbs.SetPixels(data);bulbs.Apply(false,false);
        Shader.SetGlobalTexture("_BDLampGrid",grid);Shader.SetGlobalTexture("_BDBulbs",bulbs);
        Shader.SetGlobalVector("_BDLampGridRect",new Vector4(lo.x,lo.y,1f/(width*Cell),1f/(height*Cell)));
    }
    static Texture2D Texture(int w,int h,TextureFormat format)=>new Texture2D(w,h,format,false,true){
        wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Point
    };
    internal void Weight(int index,float strength)=>data[index+1].a=strength;
    internal void Upload(){bulbs.SetPixels(data);bulbs.Apply(false,false);}
    internal void Dispose(){Object.Destroy(grid);Object.Destroy(bulbs);}
}
