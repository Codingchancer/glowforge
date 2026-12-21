# Draws GlowForge.ico (the app, window and tray icon) in every size Windows uses: python tools/make-icon.py [out.ico]
from PIL import Image, ImageDraw
import numpy as np
S=1024; k=S/32
y,x=np.mgrid[0:S,0:S]+0.5
cx=cy=16*k; r=14*k
d=np.sqrt((x-cx)**2+(y-cy)**2)/r
t=np.clip(d,0,1)[...,None]
white=np.array([255,255,255.]); rim=np.array([108,124,230.])
rgb=white*(1-t)+rim*t
alpha=np.clip((r-np.sqrt((x-cx)**2+(y-cy)**2))+0.5,0,1)  # anti-aliased disc
img=np.dstack([rgb,alpha[...,None]*255]).astype(np.uint8)
im=Image.fromarray(img,'RGBA')
dr=ImageDraw.Draw(im)
w=2.5*k; rr=13*k
dr.ellipse([cx-rr-w/2,cy-rr-w/2,cx+rr+w/2,cy+rr+w/2],outline=(227,131,192,255),width=int(w))
sizes=[256,128,64,48,40,32,24,20,16]
imgs=[im.resize((s,s),Image.LANCZOS) for s in sizes]
import sys
imgs[0].save(sys.argv[1] if len(sys.argv) > 1 else 'GlowForge.ico',sizes=[(s,s) for s in sizes],append_images=imgs[1:])
