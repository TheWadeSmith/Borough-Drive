using System.Collections.Generic;
using System;
using UnityEngine;
using UnityEngine.Rendering;

static class StorefrontMeshes
{
    public static void Build(Action<string,UnityEngine.Object> save,Transform parent,ShopSign[] signs,string layer,Texture2D texture,Shader shader){
        if(!texture)throw new System.IO.InvalidDataException("Missing sign atlas "+layer);
        var material=new Material(shader){name=layer+" print"};
        material.SetTexture("_MainTex",texture);
        save(layer+"-material",material);
        var tiles=new Dictionary<Vector2Int,List<ShopSign>>();
        foreach(var s in signs){
            var key=new Vector2Int(Mathf.FloorToInt(s.x/96),Mathf.FloorToInt(s.z/96));
            if(!tiles.TryGetValue(key,out var list)) tiles.Add(key,list=new List<ShopSign>());
            list.Add(s);
        }
        foreach(var tile in tiles){
            var vertices=new List<Vector3>();var uvs=new List<Vector2>();var indices=new List<int>();
            foreach(var sign in tile.Value){
                var center=new Vector3(sign.x,sign.y,sign.z);
                var right=new Vector3(-sign.nz,0,sign.nx);
                var outward=new Vector3(sign.nx,0,sign.nz);
                var up=Vector3.up*(sign.h>0?sign.h*.5f:.375f);
                var path=sign.printPath;
                bool curved=path!=null&&path.Length>=4&&path.Length<=66&&path.Length%2==0;
                int columns=curved?path.Length/2:2;
                int start=vertices.Count;
                for(int col=0;col<columns;col++){
                    float t=col/(float)(columns-1);
                    var axis=curved?right*path[2*col]+outward*path[2*col+1]:right*((t-.5f)*sign.w);
                    vertices.Add(center+axis-up);vertices.Add(center+axis+up);
                    if(sign.turnPrint){
                        uvs.Add(new Vector2(sign.u+sign.uw,sign.v+t*sign.vh));
                        uvs.Add(new Vector2(sign.u,sign.v+t*sign.vh));
                    }else{
                        uvs.Add(new Vector2(sign.u+t*sign.uw,sign.v));
                        uvs.Add(new Vector2(sign.u+t*sign.uw,sign.v+sign.vh));
                    }
                    if(col==0)continue;
                    int i=start+2*(col-1);
                    indices.AddRange(new[]{i,i+1,i+3,i,i+3,i+2});
                }
            }
            var mesh=new Mesh{name=layer+" "+tile.Key,indexFormat=vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
            mesh.SetVertices(vertices);mesh.SetUVs(0,uvs);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();
            save(mesh.name,mesh);
            var go=new GameObject(mesh.name);go.transform.SetParent(parent,false);
            go.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
        }
    }
}
