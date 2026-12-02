using System.Collections.Generic;
using UnityEngine;

// Geometry is page-owned. The district keeps break state after this page leaves memory.
public sealed class TownRoadsidePage : MonoBehaviour
{
    internal readonly List<Mesh> meshes=new();
    DistrictFurniture furniture;
    FurnitureTile tile;
    int[] ids;
    internal void Register(DistrictFurniture owner,FurnitureTile railTile,int[] railIds)
    {
        furniture=owner;tile=railTile;ids=railIds;
        furniture.BindStreamed(tile,ids);
    }
    void OnEnable()
    {
        if(furniture && ids!=null)furniture.BindStreamed(tile,ids);
    }
    void OnDisable()
    {
        if(furniture && ids!=null)furniture.UnbindStreamed(tile,ids);
    }
    void OnDestroy()
    {
        foreach(var mesh in meshes)Destroy(mesh);
    }
}
