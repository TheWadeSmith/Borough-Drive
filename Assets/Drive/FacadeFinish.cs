using System.Collections.Generic;
using UnityEngine;

// Old districts stored the ground-floor trim boxes as untextured vertices.
// Match the original directed footprint edge and its material in district coordinates.
internal sealed class FacadeFinish
{
    struct Wall {
        public Vector2 start, direction;
        public float length, baseHeight;
        public Color32 finish;
    }
    readonly Dictionary<Vector2Int,List<Wall>> walls = new();
    readonly List<Mesh> relief = new();
    static Vector2 Plan(Vector3 p) => new(p.x,p.z);
    static Vector2Int Cell(Vector2 p) => Vector2Int.FloorToInt(p*4);
    static bool Near(float a,float b) => Mathf.Abs(a-b)<.002f;

    public void Collect(string title,Mesh mesh,Vector3[] p,Color32[] colors)
    {
        if(title.StartsWith("Architectural relief")){relief.Add(mesh);return;}
        if(!title.StartsWith("Buildings")&&!title.StartsWith("Arcade shops"))return;
        for(int i=0;i+3<p.Length;i++){
            var tint=colors[i];
            int kind=tint.a%32;
            if(kind!=1&&kind!=3&&kind!=10&&kind!=13&&kind!=14&&kind!=15&&kind!=16)continue;
            Vector2 a=Plan(p[i]),b=Plan(p[i+3]);
            if(a!=Plan(p[i+1])||b!=Plan(p[i+2])||p[i+1].y<=p[i].y)continue;
            float length=Vector2.Distance(a,b);
            if(length<2.9f)continue;
            tint.a=(byte)(64+kind);
            var cell=Cell(a);
            if(!walls.TryGetValue(cell,out var list))walls[cell]=list=new List<Wall>();
            list.Add(new Wall{start=a,direction=(b-a)/length,length=length,baseHeight=p[i].y,finish=tint});
            i+=3;
        }
    }
    public void Apply()
    {
        foreach(var mesh in relief){
            var uv=mesh.uv;
            var colors=mesh.colors32;
            var pos=mesh.vertices;
            bool changed=false;
            for(int i=0;i+19<pos.Length;i++){
                if(colors[i].a!=0||!Near(uv[i].x,uv[i+1].x)||!Near(uv[i].y,uv[i+3].y)||
                   pos[i+1]!=pos[i+4]||pos[i]!=pos[i+11]||pos[i+3]!=pos[i+12])continue;
                float lo=uv[i].y,hi=uv[i+1].y;
                // The recess depth distinguishes the structural boxes from door frames and furnishings.
                float depth=Vector2.Distance(Plan(pos[i+4]),Plan(pos[i+5]));
                float offset;
                if(Near(lo,.1f)&&(Near(hi,.48f)||Near(hi,1.03f))&&Near(depth,.415f))offset=.055f;
                else if(Near(lo,.1f)&&hi<=3.522f&&Near(depth,.44f))offset=.08f;
                else if(Near(hi-lo,.24f)&&hi<=3.682f&&Near(depth,.50f))offset=.14f;
                else continue;
                Vector2 tangent=(Plan(pos[i+3])-Plan(pos[i])).normalized;
                Vector2 start=Plan(pos[i])-tangent*uv[i].x-new Vector2(tangent.y,-tangent.x)*offset;
                var cell=Cell(start);
                Wall best=default;
                float nearest=float.PositiveInfinity;
                for(int x=-1;x<=1;x++)for(int z=-1;z<=1;z++){
                    if(!walls.TryGetValue(cell+new Vector2Int(x,z),out var matches))continue;
                    foreach(var w in matches){
                        if((start-w.start).sqrMagnitude>.0004f||Vector2.Dot(tangent,w.direction)<.9999f||uv[i+3].x>w.length+.025f)continue;
                        float dy=Mathf.Abs(pos[i+1].y-w.baseHeight);
                        if(dy<nearest){nearest=dy;best=w;}
                    }
                }
                if(float.IsPositiveInfinity(nearest))continue;
                for(int j=0;j<20;j++){
                    var c=best.finish;
                    if(j>=8){c.r=(byte)Mathf.RoundToInt(c.r*.78f);c.g=(byte)Mathf.RoundToInt(c.g*.78f);c.b=(byte)Mathf.RoundToInt(c.b*.78f);}
                    colors[i+j]=c;
                }
                uv[i+5].y+=depth;uv[i+6].y+=depth;
                uv[i+8].x-=depth;uv[i+9].x-=depth;
                uv[i+14].x+=depth;uv[i+15].x+=depth;
                uv[i+16].y-=depth;uv[i+19].y-=depth;
                changed=true;i+=19;
            }
            if(changed){mesh.colors32=colors;mesh.uv=uv;}
        }
    }
}
