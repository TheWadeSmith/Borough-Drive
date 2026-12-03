using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Short-lived bodies use the original mesh, paint and atlas coordinates.
sealed class FractureFragments
{
    readonly Transform parent;
    readonly Vector3 anchor,velocity;
    readonly GameObject[] parts=new GameObject[2];
    readonly Bounds[] bounds=new Bounds[2];
    public FractureFragments(Transform parent,Vector3 anchor,Vector3 push){
        this.parent=parent;this.anchor=anchor;velocity=Vector3.ClampMagnitude(push*.46f,8);
    }
    GameObject Root(int part){
        if(parts[part])return parts[part];
        var root=new GameObject("Loose street furniture");root.layer=2;root.transform.SetParent(parent,false);
        root.transform.position=anchor;root.AddComponent<FurnitureFragment>();parts[part]=root;return root;
    }
    public void Add(Mesh source,List<int> faces,MeshRenderer renderer){
        if(renderer.name.StartsWith("Storefront glazing")&&faces.Count==6){
            ScatterGlass(source.vertices,faces,renderer.sharedMaterial);return;
        }
        AddFaces(source,faces,renderer,Matrix4x4.identity);
    }
    void ScatterGlass(Vector3[] vertices,List<int> faces,Material material){
        var corners=new[]{vertices[faces[0]],vertices[faces[1]],vertices[faces[2]],vertices[faces[5]]};
        var centre=Vector3.Lerp(corners[0],corners[2],.44f);
        for(int i=0;i<4;i++){
            Vector3 a=corners[i],b=corners[(i+1)%4],pivot=(a+b+centre)/3;
            var piece=new GameObject("Falling glass");piece.transform.SetParent(parent,false);piece.transform.position=pivot;
            var mesh=new Mesh{vertices=new[]{a-pivot,b-pivot,centre-pivot},triangles=new[]{0,1,2}};
            mesh.RecalculateNormals();piece.AddComponent<OwnedFurnitureMesh>().mesh=mesh;piece.AddComponent<FurnitureFragment>();
            piece.AddComponent<MeshFilter>().sharedMesh=mesh;piece.AddComponent<MeshRenderer>().sharedMaterial=material;
            var body=piece.AddComponent<Rigidbody>();body.linearVelocity=velocity+(pivot-centre).normalized*.9f;
            body.angularVelocity=Vector3.Cross(pivot-centre,Vector3.forward+Vector3.up)*2;
            Object.Destroy(piece,.65f);
        }
    }
    void AddFaces(Mesh source,List<int> faces,MeshRenderer renderer,Matrix4x4 matrix){
        var p=source.vertices;var normals=source.normals;var col=source.colors32;var uv=source.uv;
        for(int part=0;part<2;part++){
            var remap=new Dictionary<int,int>();var verts=new List<Vector3>();var ns=new List<Vector3>();
            var colors=new List<Color32>();var tex=new List<Vector2>();var tris=new List<int>();
            for(int i=0;i<faces.Count;i+=3){
                float height=matrix.MultiplyPoint3x4((p[faces[i]]+p[faces[i+1]]+p[faces[i+2]])/3).y-anchor.y;
                if((height>.81f?1:0)!=part)continue;
                for(int j=0;j<3;j++){
                    int old=faces[i+j];
                    if(!remap.TryGetValue(old,out int index)){
                        index=verts.Count;remap.Add(old,index);verts.Add(matrix.MultiplyPoint3x4(p[old])-anchor);
                        if(normals.Length==p.Length)ns.Add(matrix.MultiplyVector(normals[old]).normalized);
                        if(col.Length==p.Length)colors.Add(col[old]);if(uv.Length==p.Length)tex.Add(uv[old]);
                    }
                    tris.Add(index);
                }
            }
            if(tris.Count==0)continue;
            var mesh=new Mesh{name=source.name+" fragment",indexFormat=verts.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
            mesh.SetVertices(verts);mesh.SetNormals(ns);mesh.SetColors(colors);mesh.SetUVs(0,tex);mesh.SetTriangles(tris,0);
            bool first=!parts[part];var root=Root(part);if(first)bounds[part]=mesh.bounds;else bounds[part].Encapsulate(mesh.bounds);
            var panel=new GameObject("Panel");panel.layer=2;panel.transform.SetParent(root.transform,false);
            panel.AddComponent<MeshFilter>().sharedMesh=mesh;panel.AddComponent<OwnedFurnitureMesh>().mesh=mesh;
            var shown=panel.AddComponent<MeshRenderer>();shown.sharedMaterial=renderer.sharedMaterial;
            var props=new MaterialPropertyBlock();renderer.GetPropertyBlock(props);shown.SetPropertyBlock(props);
        }
    }
    public void CopyMast(GameObject mast,string shaftName){
        // A guest can have hidden the intact mount pending host confirmation.
        foreach(var mesh in mast.GetComponentsInChildren<MeshFilter>(true)){
            int part=mesh.name==shaftName?0:1;
            bool first=!parts[part];
            var root=Root(part);
            var piece=new GameObject(mesh.name);
            piece.layer=root.layer;
            piece.transform.SetParent(root.transform,false);
            piece.transform.SetPositionAndRotation(mesh.transform.position,mesh.transform.rotation);
            piece.transform.localScale=mesh.transform.lossyScale;
            piece.AddComponent<MeshFilter>().sharedMesh=mesh.sharedMesh;
            var renderer=piece.AddComponent<MeshRenderer>();
            renderer.sharedMaterials=mesh.GetComponent<MeshRenderer>().sharedMaterials;
            var local=renderer.bounds;local.center-=anchor;
            if(first)bounds[part]=local;else bounds[part].Encapsulate(local);
        }
    }
    public void CopyProp(GameObject prop){
        var model=prop.GetComponent<MeshFilter>();var renderer=prop.GetComponent<MeshRenderer>();
        if(!model&&prop.GetComponent<SignMount>()){
            CopyMast(prop,"Galvanized sign post");return;
        }
        if(!model||!renderer)return;
        if(prop.GetComponent<OwnedFurnitureMesh>()){
            AddFaces(model.sharedMesh,new List<int>(model.sharedMesh.triangles),renderer,prop.transform.localToWorldMatrix);
        }else{
            var root=Root(0);root.transform.rotation=prop.transform.rotation;root.transform.localScale=prop.transform.localScale;
            root.AddComponent<MeshFilter>().sharedMesh=model.sharedMesh;root.AddComponent<MeshRenderer>().sharedMaterials=renderer.sharedMaterials;
            bounds[0]=model.sharedMesh.bounds;
        }
    }
    public void Finish(DriveCar ignoreVehicle=null){
        // Loose signs and fences keep contact with the ground without snagging the passing car.
        var vehicleColliders=ignoreVehicle?ignoreVehicle.GetComponentsInChildren<Collider>():null;
        for(int i=0;i<parts.Length;i++){
            var root=parts[i];if(!root)continue;
            var box=root.AddComponent<BoxCollider>();box.center=bounds[i].center;
            box.size=Vector3.Max(Vector3.one*.06f,bounds[i].size*.85f);
            if(vehicleColliders!=null)foreach(var vehicleCollider in vehicleColliders)
                if(vehicleCollider.enabled)Physics.IgnoreCollision(box,vehicleCollider);
            var body=root.AddComponent<Rigidbody>();body.mass=i==0?8:3;body.centerOfMass=box.center;
            body.linearVelocity=velocity+Vector3.up*(i==0?.6f:1.5f);
            body.angularVelocity=Vector3.Cross(Vector3.up,velocity+Vector3.right)*(i==0?.8f:-1.1f);
            if(i==1&&parts[0])Physics.IgnoreCollision(box,parts[0].GetComponent<Collider>());
            Object.Destroy(root,5.5f);
        }
    }
}
public sealed class FurnitureFragment:MonoBehaviour {}
