using UnityEngine;
using TMPro;

// Only the selected imports are referenced by gameplay.
public sealed class CityAssetSet : ScriptableObject
{
    public AudioClip navigate, confirm, ready;
    public AudioClip[] pavement;
    public AudioClip shelteredWind, openWind, publicChatter, nearbyWater;
    public AudioClip[] birdCalls, cricketCalls;
    public Texture2D turf, splatter;
    public TMP_FontAsset noticeFont;
    public Shader noticeShape;
    public Mesh trafficCone;
    public GameObject curbBin;
    public Material streetAtlas;
    public Mesh[] modernCityMeshes;
    public Material modernBuildings, modernStreetProps, modernFurniture;
    public GameObject londonPhone, londonPillar, londonBin, londonRoofA, londonRoofB, gaiaShrub;
    public Material gaiaGrass, gaiaSoil, gaiaSand, gaiaLeaves;
    public Material urbanGround;
    public TerrainLayer urbanPavingLayer;
    public TerrainLayer[] gaiaTerrainLayers;
    public Material gaiaTerrainMaterial;
    static CityAssetSet current;
    public static CityAssetSet Current => current ? current : current = Resources.Load<CityAssetSet>("CityAssetSet");

    public static AudioSource InterfaceVoice(GameObject owner)
    {
        var voice = DriveSound.Source(owner,DriveSound.Bus.Interface);
        voice.playOnAwake = false;
        voice.ignoreListenerPause = true;
        return voice;
    }
}
