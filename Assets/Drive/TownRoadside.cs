using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class TownRoadside : MonoBehaviour
{
    const uint IndexMagic=0x31495352, PageMagic=0x31505352;
    const int MaxPages=16384, MaxOwners=120000, MaxPerPage=2048, MaxSectionBytes=32*1024*1024;
    const string ArchivePath="Town/Roadside/", RootPrefix="Town section ";
    internal const int FirstOwner=1<<29;

    sealed class PageIndex
    {
        internal int start, count;
        internal Transform attached;
        internal bool failed;
    }

    readonly Dictionary<int,PageIndex> index=new();
    DistrictFurniture furniture;
    string archive;
    Material surface;
    bool dirty;

    internal static void Attach(DistrictSession session,DistrictFurniture furniture,Material surface)
    {
        if(!session.Town || session.Location.area==null || !surface)return;
        try
        {
            using var zip=ZipFile.OpenRead(session.Location.area.path);
            if(zip.GetEntry(ArchivePath+"Index.bin")==null)return;
            var component=session.Town.gameObject.AddComponent<TownRoadside>();
            component.furniture=furniture;
            component.surface=surface;
            component.archive=session.Location.area.path;
            try
            {
                component.ReadIndex(zip,session.Map.town.pages.Length);
                component.BindPages();
            }
            catch
            {
                Destroy(component);
                throw;
            }
        }
        catch(Exception error) when(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
        {
            Debug.LogWarning("Municipal roadside scenery could not be loaded: "+error.Message);
        }
    }

    void ReadIndex(ZipArchive zip,int pageCount)
    {
        using var reader=new BinaryReader(new MemoryStream(GeneratedArea.Read(zip,ArchivePath+"Index.bin",2*1024*1024)));
        if(reader.ReadUInt32()!=IndexMagic)throw new InvalidDataException("Invalid roadside index");
        int records=reader.ReadInt32(), previous=-1;
        if(records<1 || records>Math.Min(pageCount,MaxPages))throw new InvalidDataException("Invalid roadside section count");
        var positions=new List<Vector3>();
        for(int i=0;i<records;i++)
        {
            int page=reader.ReadInt32(), count=reader.ReadInt32();
            if(page<=previous || page>=pageCount || count<0 || count>MaxPerPage ||
                positions.Count+count>MaxOwners || zip.GetEntry(ArchivePath+page+".bin")==null)
                throw new InvalidDataException("Invalid roadside section index");
            index.Add(page,new PageIndex{start=FirstOwner+positions.Count,count=count});
            previous=page;
            for(int j=0;j<count;j++)positions.Add(Position(reader));
        }
        if(reader.BaseStream.Position!=reader.BaseStream.Length)throw new InvalidDataException("Extra roadside index data");
        furniture.InitializeStreamed(positions);
    }

    void OnTransformChildrenChanged()=>dirty=true;
    void LateUpdate()
    {
        if(dirty)BindPages();
    }

    void BindPages()
    {
        dirty=false;
        ZipArchive zip=null;
        bool changed=false;
        try
        {
            foreach(Transform child in transform)
            {
                if(!child.gameObject.activeSelf || !child.name.StartsWith(RootPrefix,StringComparison.Ordinal) ||
                    !int.TryParse(child.name.Substring(RootPrefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int section) ||
                    !index.TryGetValue(section-1,out var page) || page.failed || page.attached==child)continue;
                try
                {
                    zip??=ZipFile.OpenRead(archive);
                    ReadPage(zip,section-1,page,child);
                    page.attached=child;
                    changed=true;
                }
                catch(Exception error) when(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
                {
                    page.failed=true;
                    Debug.LogWarning("Roadside scenery in town section "+section+" could not be loaded: "+error.Message);
                }
            }
        }
        finally {zip?.Dispose();}
        if(changed)Physics.SyncTransforms();
    }

    void ReadPage(ZipArchive zip,int index,PageIndex page,Transform root)
    {
        using var r=new BinaryReader(new MemoryStream(GeneratedArea.Read(zip,ArchivePath+index+".bin",MaxSectionBytes)));
        if(r.ReadUInt32()!=PageMagic || r.ReadInt32()!=page.count)throw new InvalidDataException("Invalid roadside page");
        var spans=new Vector2Int[page.count];
        for(int i=0;i<spans.Length;i++)spans[i]=new Vector2Int(r.ReadInt32(),r.ReadInt32());
        var container=new GameObject("Roadside scenery");
        container.transform.SetParent(root,false);
        var lifetime=container.AddComponent<TownRoadsidePage>();
        try
        {
            ReadMesh(r,lifetime,"Municipal solid barriers",true);
            var rails=ReadMesh(r,lifetime,"Street furniture bodies municipal",true);
            ReadMesh(r,lifetime,"Municipal roadside vegetation",false);
            if(r.BaseStream.Position!=r.BaseStream.Length || (rails==null)!=(page.count==0))
                throw new InvalidDataException("Roadside geometry and index disagree");
            if(rails!=null)
            {
                var ids=new int[spans.Length];
                for(int i=0;i<ids.Length;i++)ids[i]=page.start+i;
                var tile=rails.AddComponent<FurnitureTile>();
                tile.BindStreamed(furniture,ids,spans);
                lifetime.Register(furniture,tile,ids);
            }
        }
        catch
        {
            container.SetActive(false);
            Destroy(container);
            throw;
        }
    }

    GameObject ReadMesh(BinaryReader reader,TownRoadsidePage page,string name,bool solid)
    {
        int n=reader.ReadInt32(), m=reader.ReadInt32();
        if(n==0 && m==0)return null;
        if(n<=0 || n>750000 || m<=0 || m>1800000 || m%3!=0 ||
            16L*n+4L*m>reader.BaseStream.Length-reader.BaseStream.Position)
            throw new InvalidDataException("Invalid roadside mesh size");
        var positions=new Vector3[n];
        var colors=new Color32[n];
        var uv=new Vector2[n];
        for(int i=0;i<n;i++)
        {
            var p=Position(reader);
            positions[i]=p;
            colors[i]=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());
            uv[i]=new Vector2(p.x,p.z);
        }
        var triangles=new int[m];
        for(int i=0;i<m;i++)
        {
            triangles[i]=reader.ReadInt32();
            if((uint)triangles[i]>=(uint)n)throw new InvalidDataException("Invalid roadside mesh index");
        }
        var mesh=new Mesh{name=name,indexFormat=n>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        page.meshes.Add(mesh);
        mesh.vertices=positions;
        mesh.colors32=colors;
        mesh.uv=uv;
        mesh.triangles=triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        var part=new GameObject(name);
        part.transform.SetParent(page.transform,false);
        part.AddComponent<MeshFilter>().sharedMesh=mesh;
        part.AddComponent<MeshRenderer>().sharedMaterial=surface;
        if(solid)part.AddComponent<MeshCollider>().sharedMesh=mesh;
        return part;
    }

    static Vector3 Position(BinaryReader reader)
    {
        var point=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
        if(!float.IsFinite(point.x+point.y+point.z) || Mathf.Abs(point.x)>200000 || Mathf.Abs(point.y)>30000 || Mathf.Abs(point.z)>200000)
            throw new InvalidDataException("Invalid roadside position");
        return point;
    }
}
