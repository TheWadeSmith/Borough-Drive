using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class StreetBlades : MonoBehaviour
{
    [Serializable] class Face {public string name; public float width; public int x,y,w,h;}
    [Serializable] class Atlas {public Face[] faces; public int width,height;}
    const float Height=.405f,Depth=.052f;

    Material material;
    readonly Dictionary<string,Mesh> meshes=new();
    void OnDestroy(){
        foreach(var mesh in meshes.Values)Destroy(mesh);
        if(material)Destroy(material);
    }
    public void Build(DistrictData map,StreetFixtures fixtures,DriveLocation location)
    {
        var atlas=JsonUtility.FromJson<Atlas>(location.Load<TextAsset>("StreetBladeLayout").text);
        var texture=location.Load<Texture2D>("StreetBlades");
        material=new Material(Resources.Load<Shader>("PrintedSign")){name="Printed aluminum signs",mainTexture=texture};
        foreach(var f in atlas.faces) meshes.Add(f.name,MakeBlade(f,atlas));
        for(int index=0;index<map.signs.Length;index++)
        {
            var s=map.signs[index];
            var post=fixtures.poles[map.lamps.Length+index].transform;
            void Mount(string name,float y,float fallback)
            {
                var blade=new GameObject(name);var tr=blade.transform;
                tr.SetParent(post,false);tr.position=new Vector3(s.x,y+post.position.y-.12f,s.z);
                tr.localRotation=Quaternion.Euler(0,StreetAngle(map.roads,name,new Vector2(s.x,s.z),fallback),0);
                blade.AddComponent<MeshFilter>().sharedMesh=meshes[name];
                blade.AddComponent<MeshRenderer>().sharedMaterial=material;
                blade.AddComponent<BoxCollider>().size=meshes[name].bounds.size;
            }
            Mount(s.a,3.84f,s.yaw);
            Mount(s.b,3.23f,s.yaw+90);
        }
        StreetFurnitureClearance.CheckPoles(fixtures);
    }
    static float StreetAngle(StreetLine[] streets,string name,Vector2 post,float fallback)
    {
        float nearest=float.PositiveInfinity,angle=fallback;
        foreach(var street in streets){
            if(street.name!=name)continue;
            for(int i=1;i<street.points.Length;i++){
                var a=street.points[i-1];var delta=street.points[i]-a;
                if(delta.sqrMagnitude<.1f)continue;
                var projected=a+delta*Mathf.Clamp01(Vector2.Dot(post-a,delta)/delta.sqrMagnitude);
                float distance=(post-projected).sqrMagnitude;
                if(distance<nearest){nearest=distance;angle=-Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg;}
            }
        }
        return angle;
    }
    static Mesh MakeBlade(Face face,Atlas atlas)
    {
        float x=face.width*.5f,y=Height*.5f,z=Depth*.5f;
        var verts=new List<Vector3>(24);var uv=new List<Vector2>(24);var indices=new List<int>(36);
        float left=(face.x+.5f)/atlas.width,right=(face.x+face.w-.5f)/atlas.width;
        float bottom=1-(face.y+face.h-.5f)/atlas.height,top=1-(face.y+.5f)/atlas.height;
        void Quad(Vector3 bl,Vector3 tl,Vector3 tr,Vector3 br,bool printed){
            int i=verts.Count;verts.AddRange(new[]{bl,tl,tr,br});
            if(printed)uv.AddRange(new[]{new Vector2(left,bottom),new Vector2(left,top),new Vector2(right,top),new Vector2(right,bottom)});
            else for(int k=0;k<4;k++)uv.Add(Vector2.one*.001f);
            indices.AddRange(new[]{i,i+1,i+2,i,i+2,i+3});
        }
        // Each outside observer sees the atlas from left to right. The reverse
        // face swaps physical corners and uses the same upright printed artwork.
        Quad(new(-x,-y,-z),new(-x,y,-z),new(x,y,-z),new(x,-y,-z),true);
        Quad(new(x,-y,z),new(x,y,z),new(-x,y,z),new(-x,-y,z),true);
        Quad(new(-x,y,-z),new(-x,y,z),new(x,y,z),new(x,y,-z),false);
        Quad(new(-x,-y,z),new(-x,-y,-z),new(x,-y,-z),new(x,-y,z),false);
        Quad(new(x,-y,-z),new(x,y,-z),new(x,y,z),new(x,-y,z),false);
        Quad(new(-x,-y,z),new(-x,y,z),new(-x,y,-z),new(-x,-y,-z),false);
        var mesh=new Mesh{name=face.name};mesh.SetVertices(verts);mesh.SetTriangles(indices,0);mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();
        return mesh;
    }
}


