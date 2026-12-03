using System;
using UnityEngine;

[Serializable]
public sealed class GaiaLandCover
{
    public int resolution;
    public string cells;
}

public sealed class DistrictLandscape : MonoBehaviour
{
    TerrainData terrainData;
    Texture2D coverTexture;
    Material[] blended;
    Material regionalGrass;
    TerrainLayer regionalGrassLayer;
    internal Material Grass => regionalGrass ? regionalGrass : CityAssetSet.Current.gaiaGrass;

    public static bool IsLondon(DistrictSession session)
    {
        var location = session.Location;
        if ((location.region+" "+location.name).IndexOf("London", StringComparison.OrdinalIgnoreCase)>=0 ||
            location.name.IndexOf("Piccadilly", StringComparison.OrdinalIgnoreCase)>=0) return true;
        return location.area != null && location.area.TryGeoOrigin(out double lat,out double lon) &&
               lat >= 51.28 && lat <= 51.70 && lon >= -.52 && lon <= .34;
    }

    public void Apply(DistrictData map, GameObject geometry)
    {
        var kit = CityAssetSet.Current;
        // Unclassified land alongside a dense shopping district is generally hardscape.
        bool urban=(map.shopSigns?.Length??0)>4*map.halfX*map.halfZ*.00009f;
        var soil=urban&&kit.urbanGround?kit.urbanGround:kit.gaiaSoil;
        var undergrowth=Resources.Load<Material>("WoodlandGround");
        if(map.temperateGrassFinish && kit.gaiaGrass)
            regionalGrass=new Material(kit.gaiaGrass){name="Temperate lawn",color=new Color(.76f,1f,.93f)};
        blended=NaturalMaterials(map,soil,Grass,kit.gaiaSand);
        foreach (var r in geometry.GetComponentsInChildren<MeshRenderer>())
        {
            if ((r.name.StartsWith("Gardens [") || r.name.StartsWith(DistrictGeometry.NaturalLawnEdgePrefix, StringComparison.Ordinal)) && Grass) r.sharedMaterial = blended?[1]??Grass;
            else if ((r.name.StartsWith("Woodland ground [") || r.name.StartsWith("Shrub beds [")) && undergrowth) r.sharedMaterial=undergrowth;
            else if (r.name.StartsWith("Coastal ground [") && kit.gaiaSand) r.sharedMaterial = blended?[2]??kit.gaiaSand;
            else if ((r.name.StartsWith("Unclassified ground [") || r.name.StartsWith("Aerial ground [") || (r.sharedMaterial && r.sharedMaterial.shader && r.sharedMaterial.shader.name=="Borough/Survey ground")) && kit.gaiaSoil) r.sharedMaterial = blended?[0]??soil;
        }
        if (map.londonRoofs != null)
        {
            int count = 0;
            foreach (var site in map.londonRoofs)
            {
                if (++count>120) break;
                if(site==null || !(Mathf.Abs(site.x)<=map.halfX && Mathf.Abs(site.z)<=map.halfZ &&
                    float.IsFinite(site.y)&&float.IsFinite(site.yaw)))continue;
                var prefab=site.model=="RoofProp2"?kit.londonRoofA:site.model=="RoofProp3"?kit.londonRoofB:null;
                if(!prefab)continue;
                var size=site.model=="RoofProp2"?new Vector3(1.06f,.76f,3.59f):new Vector3(4.08f,.77f,2.02f);
                Fit(prefab,geometry.transform,new Vector3(site.x,site.y,site.z),Quaternion.Euler(0,site.yaw,0),size,false);
            }
        }
        BuildTerrain(map,kit,urban);
    }

    Material[] NaturalMaterials(DistrictData map,Material soil,Material grass,Material sand){
        if(string.IsNullOrEmpty(map.groundBlend)||map.groundBlend.Length>6000000||!soil||!grass||!sand)return null;
        byte[] bytes;
        try{bytes=Convert.FromBase64String(map.groundBlend);}catch(FormatException){return null;}
        int U32(int at)=>(bytes[at]<<24)|(bytes[at+1]<<16)|(bytes[at+2]<<8)|bytes[at+3];
        if(bytes.Length<24||U32(0)!=unchecked((int)0x89504e47)||U32(16)<2||U32(16)>1536||U32(20)<2||U32(20)>1536)return null;
        var shader=Resources.Load<Shader>("NaturalGroundBlend");
        if(!shader)return null;
        coverTexture=new Texture2D(2,2,TextureFormat.RGBA32,true,true){wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear};
        if(!coverTexture.LoadImage(bytes,true))return null;
        var sources=new[]{soil,grass,sand};
        var slots=new[]{"_Soil","_Grass","_Sand"};
        var result=new Material[3];
        for(int i=0;i<3;i++){
            var mat=result[i]=new Material(shader){name=sources[i].name+" natural edge"};
            mat.SetTexture("_Cover",coverTexture);
            mat.SetVector("_InverseSize",new Vector4(.5f/map.halfX,.5f/map.halfZ,0,0));
            mat.SetVector("_BaseLayer",i==0?new Vector4(1,0,0,0):i==1?new Vector4(0,1,0,0):new Vector4(0,0,1,0));
            for(int j=0;j<3;j++){
                mat.SetTexture(slots[j],sources[j].mainTexture);
                mat.SetTextureScale(slots[j],sources[j].mainTextureScale);
                mat.SetTextureOffset(slots[j],sources[j].mainTextureOffset);
                mat.SetColor(slots[j]+"Tint",sources[j].color);
            }
        }
        return result;
    }

    void BuildTerrain(DistrictData map, CityAssetSet kit, bool urban)
    {
        var coverage=map.gaiaTerrain;
        if (coverage==null || (coverage.resolution!=128 && coverage.resolution!=256) ||
            kit.gaiaTerrainLayers?.Length!=3 || !kit.gaiaTerrainMaterial) return;
        int n=coverage.resolution;
        if(coverage.cells==null || coverage.cells.Length!=4*((n*n+2)/3))return;
        byte[] cells;
        try{cells=Convert.FromBase64String(coverage.cells);}catch(FormatException){return;}
        if(cells.Length!=n*n)return;
        float min=float.PositiveInfinity,max=float.NegativeInfinity;
        foreach(float h in map.ground.values){min=Mathf.Min(min,h);max=Mathf.Max(max,h);}
        if(!float.IsFinite(min)||!float.IsFinite(max))return;
        float range=Mathf.Max(1,max-min);
        var heights=new float[n+1,n+1];
        var holes=new bool[n,n];
        var layers=new float[n,n,3];
        for(int z=0;z<=n;z++)for(int x=0;x<=n;x++)
        {
            float east=(2f*x/n-1)*map.halfX, north=(2f*z/n-1)*map.halfZ;
            // Precise surveyed grass and sand polygons sit over the continuous height field.
            heights[z,x]=Mathf.Clamp01((map.ground.Height(east,north)-min)/range);
            if(x==n||z==n)continue;
            int layer=cells[z*n+x];
            holes[z,x]=layer>=1 && layer<=3;
            int total=0;
            for(int dz=-1;dz<=1;dz++)for(int dx=-1;dx<=1;dx++){
                int sample=cells[Mathf.Clamp(z+dz,0,n-1)*n+Mathf.Clamp(x+dx,0,n-1)];
                if(sample<1||sample>3)continue;
                int weight=(dx==0?2:1)*(dz==0?2:1);
                layers[z,x,sample-1]+=weight;total+=weight;
            }
            if(total==0)layers[z,x,0]=1;
            else for(int k=0;k<3;k++)layers[z,x,k]/=total;
        }
        var surfaces=kit.gaiaTerrainLayers;
        if(urban && kit.urbanPavingLayer)
            surfaces=new[]{kit.urbanPavingLayer,surfaces[1],surfaces[2]};
        if(regionalGrass && surfaces[1]){
            regionalGrassLayer=Instantiate(surfaces[1]);
            regionalGrassLayer.diffuseRemapMax=regionalGrass.color;
            surfaces=new[]{surfaces[0],regionalGrassLayer,surfaces[2]};
        }
        terrainData=new TerrainData{name="Survey elevations with Gaia Pro ground layers",heightmapResolution=n+1,
            size=new Vector3(2*map.halfX,range,2*map.halfZ),alphamapResolution=n,terrainLayers=surfaces};
        terrainData.SetHeights(0,0,heights);
        terrainData.SetHoles(0,0,holes);
        terrainData.SetAlphamaps(0,0,layers);
        var ground=new GameObject("Gaia Pro landscape");
        ground.transform.SetParent(transform,false);
        ground.transform.localPosition=new Vector3(-map.halfX,min-.22f,-map.halfZ);
        var terrain=ground.AddComponent<Terrain>();
        terrain.terrainData=terrainData;
        // The traced surface meshes own collision, including at holes and material boundaries.
        terrain.materialTemplate=kit.gaiaTerrainMaterial;
        terrain.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        terrain.heightmapPixelError=1;
        terrain.basemapDistance=800;
        terrain.allowAutoConnect=false;
        terrain.Flush();

        if(!kit.gaiaShrub || !kit.gaiaLeaves)return;
        var random=new System.Random(3179);
        int placed=0;
        for(int z=2;z<n-2&&placed<64;z++)for(int x=2;x<n-2&&placed<64;x++)
        {
            if(cells[z*n+x]!=2 || (placed>0 && random.NextDouble()>.065)) continue;
            if(cells[(z-1)*n+x]==2 && cells[(z+1)*n+x]==2 && cells[z*n+x-1]==2 && cells[z*n+x+1]==2)continue;
            float east=((x+.5f)*2/n-1)*map.halfX,north=((z+.5f)*2/n-1)*map.halfZ;
            float h=.46f+(float)random.NextDouble()*.42f;
            var shrub=Fit(kit.gaiaShrub,transform,new Vector3(east,map.ground.Height(east,north)+.16f,north),
                Quaternion.Euler(0,random.Next(360),0),new Vector3(h*1.22f,h,h*1.12f),false);
            if(!shrub)continue;
            foreach(var renderer in shrub.GetComponentsInChildren<MeshRenderer>())renderer.sharedMaterial=kit.gaiaLeaves;
            placed++;
        }
    }

    public static Quaternion FaceNearestRoad(DistrictData map,Vector2 site)
    {
        float best=float.PositiveInfinity;
        Vector2 facing=Vector2.up;
        foreach(var road in map.roads)
        {
            if(road.points==null)continue;
            for(int i=1;i<road.points.Length;i++)
            {
                var a=road.points[i-1];var edge=road.points[i]-a;
                if(edge.sqrMagnitude<.0001f)continue;
                var delta=a+edge*Mathf.Clamp01(Vector2.Dot(site-a,edge)/edge.sqrMagnitude)-site;
                if(delta.sqrMagnitude>=best||delta.sqrMagnitude<.001f)continue;
                best=delta.sqrMagnitude;facing=delta;
            }
        }
        return Quaternion.LookRotation(new Vector3(facing.x,0,facing.y));
    }

    public static GameObject Fit(GameObject prefab,Transform parent,Vector3 at,Quaternion rotation,Vector3 size,bool collides)
    {
        var root=new GameObject(prefab.name);
        root.transform.SetParent(parent,false);
        var pivot=new GameObject("Fitted model").transform;
        pivot.SetParent(root.transform,false);
        var art=Instantiate(prefab,pivot,false);
        art.transform.localPosition=Vector3.zero;
        foreach(var c in art.GetComponentsInChildren<Collider>(true))c.enabled=false;
        var renderers=art.GetComponentsInChildren<MeshRenderer>(true);
        if(renderers.Length==0){Destroy(root);return null;}
        var bounds=new Bounds();bool first=true;
        foreach(var r in renderers)
        {
            var b=r.localBounds;var matrix=pivot.worldToLocalMatrix*r.localToWorldMatrix;
            for(int i=0;i<8;i++){
                var point=matrix.MultiplyPoint3x4(b.center+Vector3.Scale(b.extents,
                    new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1)));
                if(first){bounds=new Bounds(point,Vector3.zero);first=false;}else bounds.Encapsulate(point);
            }
        }
        if(bounds.size.x<.001f||bounds.size.y<.001f||bounds.size.z<.001f){Destroy(root);return null;}
        pivot.localScale=new Vector3(size.x/bounds.size.x,size.y/bounds.size.y,size.z/bounds.size.z);
        pivot.localPosition=Vector3.up*(size.y*.5f)-Vector3.Scale(bounds.center,pivot.localScale);
        root.transform.SetLocalPositionAndRotation(at,rotation);
        if(collides){
            var box=root.AddComponent<BoxCollider>();box.center=Vector3.up*(size.y*.5f);box.size=size;
        }
        return root;
    }
    void OnDestroy(){
        if(terrainData)Destroy(terrainData);
        if(regionalGrassLayer)Destroy(regionalGrassLayer);
        if(regionalGrass)Destroy(regionalGrass);
        if(coverTexture)Destroy(coverTexture);
        if(blended!=null)foreach(var mat in blended)Destroy(mat);
    }
}
