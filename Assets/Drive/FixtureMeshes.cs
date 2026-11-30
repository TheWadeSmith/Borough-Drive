using System.Collections.Generic;
using System;
using UnityEngine;

// The source groups meshes into map tiles. Reassemble each fixture at import
// time so its mast, arm, lens and sign hardware move as a single object.
sealed class FixtureMeshes
{
    sealed class Geometry
    {
        public readonly List<Vector3> points=new();
        public readonly List<Vector2> uvs=new();
        public readonly List<Color32> colors=new();
        public Bounds foot;
        public bool hasFoot;
    }
    readonly Geometry[] parts;
    readonly Vector2[] locations;
    readonly int lamps;
    public FixtureMeshes(DistrictData map)
    {
        lamps=map.lamps.Length;
        locations=new Vector2[lamps+map.signs.Length];
        parts=new Geometry[locations.Length];
        for(int i=0;i<parts.Length;i++){
            parts[i]=new Geometry();
            locations[i]=i<lamps?map.lamps[i]:new Vector2(map.signs[i-lamps].x,map.signs[i-lamps].z);
        }
    }

    public bool Collect(string title,Vector3[] points,Vector2[] uvs,Color32[] colors,int[] indices)
    {
        bool lamp=title.StartsWith("Lamp posts [")||title.StartsWith("Lamp arms [")||title.StartsWith("Lamp heads [")||title.StartsWith("Lamp glass [");
        if(!lamp&&!title.StartsWith("Street posts [")&&!title.StartsWith("Sign brackets ["))return false;
        for(int t=0;t<indices.Length;t+=3){
            Vector3 p=points[indices[t]];
            var xz=new Vector2(p.x,p.z);
            int nearest=lamp?0:lamps,stop=lamp?lamps:parts.Length;
            float best=float.MaxValue;
            for(int i=nearest;i<stop;i++){
                float d=(locations[i]-xz).sqrMagnitude;
                if(d<best){best=d;nearest=i;}
            }
            var part=parts[nearest];
            for(int j=0;j<3;j++){
                int k=indices[t+j];var v=points[k];
                part.points.Add(v);part.uvs.Add(uvs[k]);part.colors.Add(colors[k]);
                if(!title.StartsWith("Lamp posts [")&&!title.StartsWith("Street posts ["))continue;
                if(part.hasFoot && v.y>part.foot.min.y+.035f)continue;
                if(part.hasFoot && v.y<part.foot.min.y-.035f)part.hasFoot=false;
                if(part.hasFoot)part.foot.Encapsulate(v);
                else{part.foot=new Bounds(v,Vector3.zero);part.hasFoot=true;}
            }
        }
        return true;
    }

    public void Finish(Action<string,UnityEngine.Object> save,Transform district,Material material)
    {
        for(int i=0;i<parts.Length;i++){
            var p=parts[i];
            if(!p.hasFoot)throw new System.IO.InvalidDataException("Missing fixture mast "+i);
            var basePoint=p.foot.center;
            int count=p.points.Count;var indices=new int[count];
            for(int j=0;j<count;j++){p.points[j]-=basePoint;indices[j]=j;}
            var mesh=new Mesh {name=(i<lamps?"Streetlight ":"Street sign ")+i};
            mesh.SetVertices(p.points);mesh.SetUVs(0,p.uvs);mesh.SetColors(p.colors);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
            save("fixture."+i,mesh);
            var go=new GameObject(mesh.name);
            go.transform.SetParent(district,false);go.transform.localPosition=basePoint;
            go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
            var pole=go.AddComponent<BreakawayPole>();pole.index=i;pole.lamp=i<lamps;
        }
    }
}
