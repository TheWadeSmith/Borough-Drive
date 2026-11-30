using UnityEngine;
using UnityEngine.Rendering;

public static class WorldLettering {
    static Font font;
    static Material ink;
    public static MeshRenderer Bind(TextMesh text){
        if(!ink){
            font=Resources.Load<Font>("Interface");
            ink=new Material(Resources.Load<Shader>("WorldLettering")){name="Depth-tested street lettering"};
            Font.textureRebuilt-=RefreshAtlas;
            Font.textureRebuilt+=RefreshAtlas;
        }
        text.font=font;
        RefreshAtlas(font);
        var renderer=text.GetComponent<MeshRenderer>();
        renderer.sharedMaterial=ink;
        renderer.shadowCastingMode=ShadowCastingMode.Off;
        return renderer;
    }
    static void RefreshAtlas(Font rebuilt){
        if(ink&&rebuilt==font)ink.mainTexture=font.material.mainTexture;
    }
}
