"""Select contiguous wall imagery supported by more than one camera."""
from functools import lru_cache
from pathlib import Path

import cv2
import numpy as np

@lru_cache(maxsize=1)
def detector():
    path=Path(__file__).with_name("PhotoModels")/"object_detection_yolox_2022nov.onnx"
    return cv2.dnn.readNetFromONNX(str(path))

def obstacles(rgb):
    h,w=rgb.shape[:2]
    scale=640/max(w,h)
    resized=cv2.resize(rgb,(max(1,round(w*scale)),max(1,round(h*scale))))
    canvas=np.full((640,640,3),114,np.uint8)
    canvas[:resized.shape[0],:resized.shape[1]]=resized
    net=detector()
    net.setInput(cv2.dnn.blobFromImage(canvas))
    rows=net.forward().reshape(-1,85)
    masks=np.zeros((h,w),np.uint8)
    offset=0
    for stride in (8,16,32):
        n=640//stride
        predictions=rows[offset:offset+n*n]
        offset+=n*n
        classes=predictions[:,5:18]  # COCO person, vehicles and street furniture
        take=np.flatnonzero(predictions[:,4]*classes.max(axis=1)>.35)
        for i in take:
            x,y,bw,bh=predictions[i,:4]
            cx=(x+i%n)*stride/scale
            cy=(y+i//n)*stride/scale
            hw,hh=np.exp([bw,bh])*stride/(2*scale)
            cv2.rectangle(masks,(int(cx-hw)-2,int(cy-hh)-2),(int(cx+hw)+2,int(cy+hh)+2),255,-1)
    return masks

def clear_rectangle(photo,support,blocked):
    """Largest rectangular run of cells with continuous cross-view support."""
    red,green,blue=photo.astype(np.float32).transpose(2,0,1)
    vegetation=(green>1.13*red)&(green>1.10*blue)
    sky=(blue>1.24*red)&(blue>1.08*green)&(blue>150)
    def cells(mask):
        return cv2.resize(mask.astype(np.float32),(16,12),interpolation=cv2.INTER_AREA)
    usable=(cells(support>.50)>.45)&(cells(vegetation|sky)<.20)&(cells(blocked>0)<.025)
    best=None;area=0
    for top in range(12):
        columns=np.ones(16,bool)
        for end in range(top,12):
            columns &= usable[end]
            runs=np.flatnonzero(np.diff(np.r_[False,columns,False]))
            for left,right in runs.reshape(-1,2):
                size=(right-left)*(end-top+1)
                if right-left>=4 and end-top>=2 and size>area:
                    area=size;best=(int(left*20),top*16,int(right*20),(end+1)*16)
    return best if area>=33 else None