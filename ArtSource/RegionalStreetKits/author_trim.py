"""Pack the existing metre-scaled finishes into regional trim strips, with a molded bead lane."""
from pathlib import Path
import numpy as np
from PIL import Image

root=Path(__file__).resolve().parents[2]/"MapSource/StreetFinishes"
for name,lanes in (("delawaretrim",("cutstone","weathertrim","shopframe","seamroof")),
                   ("chesapeaketrim",("cutstone","shopframe","weathertrim","seamroof")),
                   ("lancastertrim",("cutstone","bevelsiding","shopframe","weathertrim"))):
    for channel in ("color","normal","surface"):
        images=[np.array(Image.open(root/(m+"-"+channel+".png"))) for m in lanes]
        result=np.concatenate([im[48:176].copy() for im in images],axis=0)
        # A turned bead and double quirk occupy the upper edge of each plank. The flat fields
        # retain their source texture. Derivatives are applied only across the moulded strip.
        y=np.arange(512)[:,None]%128
        relief=.13*np.exp(-((y-23)/4)**2)-.07*np.exp(-((y-15)/2)**2)-.08*np.exp(-((y-31)/2)**2)
        if channel=="color":
            result=np.clip(result.astype(float)+relief[:,:,None]*40,0,255).astype("uint8")
        elif channel=="normal":
            result[:,:,1]=np.clip(result[:,:,1].astype(float)+np.gradient(relief[:,0])[:,None]*490,0,255)
        Image.fromarray(result).save(root/(name+"-"+channel+".png"))

