using System.Collections.Generic;
using UnityEngine;

// Eight contact locations travel with each car in its normal driving snapshot.
// The surface shader applies them directly to the exterior panel geometry.
public sealed class CarSpatter
{
    readonly List<Material> finishes = new();
    readonly Vector4[] marks = new Vector4[8];
    int count;
    public ulong Packed { get; private set; }

    public static byte Encode(Vector3 contact)
    {
        int x = Mathf.Clamp(Mathf.RoundToInt((contact.x + 1f) * 6f), 0, 12);
        int z = Mathf.Clamp(Mathf.RoundToInt((contact.z + 2.25f) * 4f), 0, 18);
        return (byte)(1 + z * 13 + x);
    }

    public void Register(Transform car, Renderer panel)
    {
        var properties = new MaterialPropertyBlock();
        panel.GetPropertyBlock(properties);
        properties.SetMatrix("_BDPanelToCar", car.worldToLocalMatrix * panel.localToWorldMatrix);
        panel.SetPropertyBlock(properties);
        foreach(var finish in panel.sharedMaterials)
            if (!finishes.Contains(finish)) finishes.Add(finish);
    }

    public void Add(byte mark)
    {
        if (mark != 0) Apply((Packed << 8) | mark);
    }

    public void Apply(ulong packed)
    {
        if (packed == Packed) return;
        Packed = packed;
        for (count = 0; count < marks.Length && packed != 0; count++, packed >>= 8)
        {
            int cell = (int)(packed & 255) - 1;
            float x = (cell % 13) / 6f - 1f;
            float z = (cell / 13) / 4f - 2.25f;
            marks[count] = new Vector4(x * .86f, .78f, z * .83f, cell + count * 7);
        }
        foreach (var finish in finishes)
        {
            finish.SetInt("_BDMarkCount", count);
            finish.SetVectorArray("_BDMarks", marks);
        }
    }

    public void CopyTo(MaterialPropertyBlock properties)
    {
        properties.SetInt("_BDMarkCount", count);
        if (count > 0) properties.SetVectorArray("_BDMarks", marks);
    }
}
