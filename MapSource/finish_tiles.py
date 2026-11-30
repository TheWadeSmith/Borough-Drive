"""Original repeating 1.92 m material samples for district construction and planting."""
import io
import numpy as np
from PIL import Image

KINDS=("brick","commonbrick","paintedbrick","clapboard","stone","stucco","metal","gravel","earth","boardwalk","hedge","bark","mulch")

def tiles(kind):
    size=256
    rng=np.random.default_rng(786+KINDS.index(kind))
    y,x=np.indices((size,size),dtype=float)/size
    grain=rng.normal(0,1,(size,size))
    def noise(n):
        table=rng.normal(0,1,(n,n))
        ix=(x*n).astype(int);iy=(y*n).astype(int)
        u=x*n-ix;v=y*n-iy
        return (1-v)*((1-u)*table[iy,ix]+u*table[iy,(ix+1)%n])+v*((1-u)*table[(iy+1)%n,ix]+u*table[(iy+1)%n,(ix+1)%n])
    broad=noise(8); fine=noise(64)
    rough=.79+grain*.025
    if kind in ("brick","commonbrick","paintedbrick","stone"):
        stone=kind=="stone"
        rows=8 if stone else 24
        course=np.floor(y*rows).astype(int)
        headers=(course%6==0) if kind=="commonbrick" else np.zeros_like(x,dtype=bool)
        cols=np.where(headers,16,4 if stone else 8)
        a=x*cols+(course%2)*.5; b=y*rows
        edge=np.minimum(np.minimum(a%1,1-a%1)/cols,np.minimum(b%1,1-b%1)/rows)
        block=np.clip((edge-.0016)*580,0,1)
        colors={"brick":(138,81,65),"commonbrick":(126,78,64),"paintedbrick":(188,177,158),"stone":(159,153,137)}
        base=np.array(colors[kind]); mortar=np.array((166,152,131) if kind=="brick" else (138,132,118))
        per=rng.normal(0,8,(rows,16))[course,np.floor(a).astype(int)%cols]
        rgb=mortar+(base-mortar)*block[:,:,None]
        light=grain*4+broad*5+block*per
        height=block*.55+fine*.11
    elif kind in ("clapboard","metal","boardwalk","bark"):
        phase=(x*12 if kind=="metal" else x*10 if kind=="boardwalk" else y*12)%1
        if kind=="bark":phase=(x*16+.32*np.sin(y*np.pi*4)+broad*.13)%1
        rib=np.cos(phase*np.pi*2)
        base={"clapboard":(185,180,164),"boardwalk":(143,124,99),"bark":(97,85,70),"metal":(147,155,151)}[kind]
        height=(.48*rib if kind in ("metal","bark") else phase*.7-(phase<.045)*.5)+fine*.08
        light=height*16+grain*3+broad*4
        rgb=np.array(base);rough=rough-(.35 if kind=="metal" else .05)
    else:
        base={"gravel":(158,150,131),"earth":(134,111,84),"hedge":(70,92,48),"mulch":(105,81,58),"stucco":(184,173,151)}[kind]
        height=fine*(.49 if kind in ("hedge","gravel") else .20)+grain*.10
        light=height*25+broad*6
        rgb=np.array(base)
    diffuse=np.clip(rgb+light[:,:,None],0,255).astype("uint8")
    dx=np.roll(height,1,axis=1)-np.roll(height,-1,axis=1)
    dy=np.roll(height,-1,axis=0)-np.roll(height,1,axis=0)
    normal=np.stack((dx,dy,np.ones_like(dx)),axis=-1)
    normal/=np.linalg.norm(normal,axis=-1,keepdims=True)
    mask=np.zeros((size,size,4),dtype="uint8")
    mask[:,:,0]=100 if kind=="metal" else 0
    mask[:,:,3]=np.clip((1-rough)*255,0,255)
    return diffuse,((normal*.5+.5)*255).astype("uint8"),mask

def pack(archive,kinds):
    from pathlib import Path
    from millwork_finishes import NAMES
    relief={"canvasspruce":"canvaswine","canvasflax":"canvaswine","buffarch":"archbrick",
            **{p+"enamel":"sashenamel" for p in ("ivory","iron","umber")},
            **{p+"base":"shopbase" for p in ("ivory","iron","umber")}}
    # Reuse the authored pore relief for every sampled stain. Save only
    # finishes referenced by geometry in this district.
    import re
    folder=Path(__file__).with_name("StreetFinishes")
    wood=sorted(k for k in set(kinds) if re.fullmatch(r"stainedwood[0-9a-f]{6}",k))
    if wood:
        with Image.open(folder/"stainedwood-grain.png") as image:
            grain=np.asarray(image).astype(np.float32)[:,:,None]/180
        for channel in ("normal","surface"):
            archive.write(folder/("stainedwood-"+channel+".png"),"Finishes/stainedwood-"+channel+".png")
        for key in wood:
            pigment=np.asarray(list(bytes.fromhex(key[-6:])))
            tile=Image.fromarray(np.clip(pigment*grain,0,255).astype(np.uint8))
            buffer=io.BytesIO()
            tile.save(buffer,format="PNG")
            archive.writestr("Finishes/"+key+"-color.png",buffer.getvalue())
    pigments=sorted(k for k in set(kinds) if re.fullmatch(r"paintedbrick[0-9a-f]{6}",k))
    if pigments:
        rgb,normal,mask=tiles("paintedbrick")
        luminance=rgb.mean(axis=2).astype(float)
        # A continuous paint film subdues the joint colour. Keep mortar relief
        # in the normal map without baking lighting into the diffuse texture.
        grain=1+(luminance-np.median(luminance))*.0025
        for key in pigments:
            pigment=np.asarray(list(bytes.fromhex(key[-6:])))
            out=io.BytesIO()
            Image.fromarray(np.clip(grain[:,:,None]*pigment,0,255).astype(np.uint8)).save(out,format="PNG")
            archive.writestr("Finishes/"+key+"-color.png",out.getvalue())
        if "paintedbrick" not in kinds:
            for channel,pixels in (("normal",normal),("surface",mask)):
                out=io.BytesIO()
                Image.fromarray(pixels).save(out,format="PNG")
                archive.writestr("Finishes/paintedbrick-"+channel+".png",out.getvalue())
    written=set()
    for kind in sorted(set(kinds).intersection((*NAMES,"stationtile","stairaggregate","brownstoneashlar","limestoneband","delawaretrim","chesapeaketrim","lancastertrim","canvaswine","canvasspruce","canvasflax","coursedstone","ivoryenamel","umberenamel","ironenamel","ivorybase","umberbase","ironbase","buffarch","limestucco","pressedbrick","buffbrick","archbrick","formedstone","sashenamel","displayglass","shopbase"))):
        for channel in ("color","normal","surface"):
            material=kind if channel=="color" else relief.get(kind,kind)
            name=material+"-"+channel+".png"
            if name in written:continue
            written.add(name)
            archive.write(Path(__file__).parent/"StreetFinishes"/name,"Finishes/"+name)
    for kind in sorted(set(kinds).intersection(KINDS)):
        for channel,pixels in zip(("color","normal","surface"),tiles(kind)):
            out=io.BytesIO()
            Image.fromarray(pixels).save(out,format="PNG")
            archive.writestr("Finishes/"+kind+"-"+channel+".png",out.getvalue())
