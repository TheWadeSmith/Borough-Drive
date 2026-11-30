using System.Collections.Generic;
using UnityEngine;

// Use the rendered water footprint and elevation. A nearby tile's bounding box can span dry streets.
internal sealed class WaterProximity
{
    internal const float ShoreRange=12, FountainRange=7;
    sealed class Surface { public Vector3[] points; public int[] indices; public Bounds bounds; }
    readonly List<Surface> surfaces=new();
    readonly List<Vector3> fountains=new();
    internal struct Hit {
        public Vector3 point;
        public float range;
        public float Gain(Vector3 at)=>range<=0?0:Mathf.SmoothStep(1,0,Vector3.Distance(point,at)/range);
    }

    public void Fountain(Vector3 point)=>fountains.Add(point);
    public void SurfaceMesh(Vector3[] points,int[] indices,Bounds bounds){
        surfaces.Add(new Surface{points=points,indices=indices,bounds=bounds});
    }
    public void Sample(Vector3 at,ref Hit best){
        float bestGain=best.Gain(at);
        foreach(var fountain in fountains)Consider(at,fountain,FountainRange,ref best,ref bestGain);
        foreach(var s in surfaces){
            if(s.bounds.SqrDistance(at)>=ShoreRange*ShoreRange)continue;
            for(int i=0;i<s.indices.Length;i+=3){
                var a=s.points[s.indices[i]];var b=s.points[s.indices[i+1]];var c=s.points[s.indices[i+2]];
                if(at.x+ShoreRange<Mathf.Min(a.x,Mathf.Min(b.x,c.x))||at.x-ShoreRange>Mathf.Max(a.x,Mathf.Max(b.x,c.x))||
                   at.z+ShoreRange<Mathf.Min(a.z,Mathf.Min(b.z,c.z))||at.z-ShoreRange>Mathf.Max(a.z,Mathf.Max(b.z,c.z)))continue;
                Consider(at,Closest(at,a,b,c),ShoreRange,ref best,ref bestGain);
            }
        }
    }
    static void Consider(Vector3 at,Vector3 point,float range,ref Hit best,ref float bestGain){
        float distance2=(at-point).sqrMagnitude;
        if(distance2>=range*range)return;
        float gain=Mathf.SmoothStep(1,0,Mathf.Sqrt(distance2)/range);
        if(gain>bestGain){best.point=point;best.range=range;bestGain=gain;}
    }
    static Vector3 Edge(Vector3 at,Vector3 start,Vector3 end){
        var line=end-start;
        return start+line*Mathf.Clamp01(Vector3.Dot(at-start,line)/Mathf.Max(1e-12f,line.sqrMagnitude));
    }
    static Vector3 Closest(Vector3 at,Vector3 a,Vector3 b,Vector3 c){
        var normal=Vector3.Cross(b-a,c-a);
        if(normal.sqrMagnitude>1e-10f){
            var projected=at-normal*(Vector3.Dot(at-a,normal)/normal.sqrMagnitude);
            if(Vector3.Dot(Vector3.Cross(b-a,projected-a),normal)>=0&&
               Vector3.Dot(Vector3.Cross(c-b,projected-b),normal)>=0&&
               Vector3.Dot(Vector3.Cross(a-c,projected-c),normal)>=0)return projected;
        }
        var p=Edge(at,a,b);var q=Edge(at,b,c);var r=Edge(at,c,a);
        if((at-q).sqrMagnitude<(at-p).sqrMagnitude)p=q;
        return (at-r).sqrMagnitude<(at-p).sqrMagnitude?r:p;
    }
}
