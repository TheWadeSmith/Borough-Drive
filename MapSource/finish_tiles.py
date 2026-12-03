"""Original repeating 1.92 m material samples for district construction and planting."""
import io
import numpy as np
from PIL import Image

KINDS=("brick","commonbrick","paintedbrick","clapboard","stone","stucco","metal","gravel","earth","boardwalk","hedge","bark","mulch","worniron","castconcrete","broomconcrete","paintedporch")
DETAIL_FINISHES=("brick","boardwalk","worniron","castconcrete","broomconcrete")
DETAIL_SIZE=512
REPEAT_METRES=1.92


def detailed_tile(kind):
    """Author nearby surfaces in metre space without baking light into albedo."""
    seed_kind="castconcrete" if kind=="broomconcrete" else kind
    rng=np.random.default_rng(61428+DETAIL_FINISHES.index(seed_kind))
    y,x=(np.indices((DETAIL_SIZE,DETAIL_SIZE),dtype=np.float32)+.5)/DETAIL_SIZE

    def noise(rows,cols=None):
        cols=rows if cols is None else cols
        field=rng.uniform(-1,1,(rows,cols)).astype(np.float32)
        u,v=x*cols,y*rows
        i,j=u.astype(int),v.astype(int)
        u,v=u-i,v-j
        u,v=u*u*(3-2*u),v*v*(3-2*v)
        right,below=(i+1)%cols,(j+1)%rows
        return ((1-v)*((1-u)*field[j,i]+u*field[j,right])
                +v*((1-u)*field[below,i]+u*field[below,right]))

    broad,grain=noise(9),noise(152)
    if kind=="brick":
        course=(y*24).astype(int)
        bond=x*8+.5*(course%2)
        edge=REPEAT_METRES*np.minimum(np.abs(bond-np.rint(bond))/8,
                                     np.abs(y*24-np.rint(y*24))/24)
        clay=np.clip((edge-.0028+.0011*grain)/.0039,0,1)
        unit=rng.uniform(-10,10,(24,8))[course,bond.astype(int)%8]
        pigment=np.array((138,81,65))+(unit+4*broad+5*grain)[...,None]
        mortar=np.array((166,152,131))+(3*broad+4*grain)[...,None]
        color=mortar+(pigment-mortar)*clay[...,None]
        height=.0023*clay+.00044*grain
        smooth=.15+.065*clay+.025*grain
        metal=0
    elif kind=="boardwalk":
        planks=x*10
        join=REPEAT_METRES*np.abs(planks-np.rint(planks))/10
        grain_run=noise(20,140)
        board=rng.uniform(-6,6,10)[planks.astype(int)]
        seam=1-np.clip((join-.0018)/.0036,0,1)
        color=np.array((147,128,103))+(board+4*broad+8*grain_run+2*grain-15*seam)[...,None]
        height=.00085*grain_run+.00015*grain-.0018*seam
        smooth=.23+.055*grain_run-.06*seam
        metal=0
    elif kind=="worniron":
        patina=noise(25)
        flecks=np.clip((grain+.24*patina-.43)*2.0,0,1)
        warmth=np.clip(-patina-.12,0,1)
        color=(np.array((86,89,89))+(5*broad+7*patina+13*flecks)[...,None]
               +warmth[...,None]*np.array((8,4,0)))
        casting=noise(208)
        pits=np.clip((-casting-.29)*1.65,0,1)
        height=.00055*patina+.00022*grain+.00018*casting-.00019*pits-.00035*flecks
        smooth=.26+.09*flecks+.035*broad
        metal=.49+.29*flecks-.15*warmth
    else:
        aggregate=noise(70)
        pores=np.clip((-grain-.49)*2.5,0,1)
        color=np.array((157,155,149))+(4*broad+6*aggregate+4*grain-9*pores)[...,None]
        height=.00040*aggregate+.00022*grain-.00045*pores
        smooth=.17+.045*broad+.028*aggregate
        metal=0
        if kind=="castconcrete":
            sand=noise(213)
            exposed=np.clip((sand+.21*aggregate-.34)*1.48,0,1)
            height+=.00031*sand+.00025*exposed
        if kind=="broomconcrete":
            # Broom marks run along V. Vary their length without creating bands in the albedo.
            bristles=noise(14,188)
            color+=.9*bristles[...,None]
            height+=.00125*bristles
            smooth-=.06+.012*bristles

    texel=REPEAT_METRES/DETAIL_SIZE
    dx=(np.roll(height,1,1)-np.roll(height,-1,1))/(2*texel)
    dy=(np.roll(height,-1,0)-np.roll(height,1,0))/(2*texel)
    normal=np.stack((dx,dy,np.ones_like(dx)),axis=-1)
    normal/=np.linalg.norm(normal,axis=-1,keepdims=True)
    packed=np.zeros((DETAIL_SIZE,DETAIL_SIZE,4),dtype=np.uint8)
    packed[...,0]=np.rint(np.clip(metal,0,1)*255)
    packed[...,3]=np.rint(np.clip(smooth,0,1)*255)
    return (np.rint(np.clip(color,0,255)).astype(np.uint8),
            np.rint((normal*.5+.5)*255).astype(np.uint8),packed)

def painted_porch_maps():
    """Quiet lengthwise grain under opaque paint on residential porch joinery."""
    samples=np.arange(DETAIL_SIZE)/DETAIL_SIZE
    u,v=np.meshgrid(samples,samples)

    def wave(a,b,phase=0):
        return np.sin(2*np.pi*(a*u+b*v)+phase)

    grain=np.sin(2*np.pi*(u+48*v+.16*wave(2,1)+.12*wave(3,-2)))
    fiber=wave(2,91)+.43*wave(3,139,1.63)+.28*wave(-2,161,.78)
    pigment=1.28*wave(1,2)+1.34*wave(2,-1,1.12)+.90*grain+.42*fiber
    color=np.rint(np.array((178,168,141))+pigment[...,None]).astype(np.uint8)

    height=.22*grain+.09*fiber
    texel_mm=1000*REPEAT_METRES/DETAIL_SIZE
    dx=(np.roll(height,1,axis=1)-np.roll(height,-1,axis=1))/(2*texel_mm)
    dy=(np.roll(height,-1,axis=0)-np.roll(height,1,axis=0))/(2*texel_mm)
    normal=np.stack((dx,dy,np.ones_like(height)),axis=-1)
    normal/=np.linalg.norm(normal,axis=-1,keepdims=True)
    surface=np.zeros((DETAIL_SIZE,DETAIL_SIZE,4),dtype=np.uint8)
    surface[...,3]=np.rint(109+grain+1.4*wave(2,-1))
    return color,np.rint((normal*.5+.5)*255).astype(np.uint8),surface


def tiles(kind):
    if kind == "paintedporch":
        return painted_porch_maps()
    if kind == "commonbrick":
        from regional_commonbrick import maps
        return maps()
    if kind in DETAIL_FINISHES:
        return detailed_tile(kind)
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
    if kind in ("paintedbrick","stone"):
        stone=kind=="stone"
        rows=8 if stone else 24
        course=np.floor(y*rows).astype(int)
        cols=4 if stone else 8
        a=x*cols+(course%2)*.5; b=y*rows
        edge=np.minimum(np.minimum(a%1,1-a%1)/cols,np.minimum(b%1,1-b%1)/rows)
        block=np.clip((edge-.0016)*580,0,1)
        colors={"paintedbrick":(188,177,158),"stone":(159,153,137)}
        base=np.array(colors[kind]); mortar=np.array((138,132,118))
        per=rng.normal(0,8,(rows,16))[course,np.floor(a).astype(int)%cols]
        rgb=mortar+(base-mortar)*block[:,:,None]
        light=grain*4+broad*5+block*per
        height=block*.55+fine*.11
    elif kind in ("clapboard","metal","bark"):
        phase=(x*12 if kind=="metal" else y*12)%1
        if kind=="bark":phase=(x*16+.32*np.sin(y*np.pi*4)+broad*.13)%1
        rib=np.cos(phase*np.pi*2)
        base={"clapboard":(185,180,164),"bark":(97,85,70),"metal":(147,155,151)}[kind]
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
