"""Original sitsike brand mark and orthographic land-dot globe, rendered from vector geometry."""
from pathlib import Path
from PIL import Image,ImageDraw,ImageFilter
import numpy as np,math,json,aggdraw
D=Path(__file__).resolve().parent
S=1024
y,x=np.mgrid[0:S,0:S]/S
grad=np.clip(.2*x+.9*y,0,1)
fill=np.stack([64+30*grad,167-94*grad,255-6*grad],axis=-1).astype('uint8')
im=Image.fromarray(fill).convert('RGBA')
mask=Image.new('L',im.size)
ImageDraw.Draw(mask).rounded_rectangle((0,0,S-1,S-1),radius=260,fill=255);im.putalpha(mask)
# Split angular S: two interlocking arcs and the terminal dot from the i.
p='M704 225 L502 225 C376 225 302 288 279 372 C253 465 295 532 381 564 L461 594 L554 487 L436 445 C387 428 402 356 471 356 L598 356 Z'
q='M310 799 L522 799 C650 799 729 735 751 649 C777 556 729 488 645 458 L566 430 L475 536 L589 576 C649 598 615 668 555 668 L414 668 Z'
g=aggdraw.Draw(im)
for shape,c in [(p,'#ffffff'),(q,'#b9f9ff')]:
 g.symbol((0,0),aggdraw.Symbol(shape),None,aggdraw.Brush(c))
g.ellipse((703,214,841,352),aggdraw.Brush('#6ef3ec'));g.flush()
im.resize((512,512),Image.Resampling.LANCZOS).save(D/'mark.png')
im.save(D.parent/'installer'/'sitsike.ico',sizes=[(k,k) for k in (16,20,24,32,40,48,64,96,128,256)])
(D/'sitsike.svg').write_text(f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024"><defs><linearGradient id="g" x1="0%" x2="20%" y1="0%" y2="90%"><stop stop-color="#40a7ff"/><stop offset="1" stop-color="#5e49f9"/></linearGradient></defs><rect width="1024" height="1024" rx="260" fill="url(#g)"/><path fill="white" d="{p}"/><path fill="#b9f9ff" d="{q}"/><circle cx="772" cy="283" r="69" fill="#6ef3ec"/></svg>''')
# Project Natural Earth 1:110m public-domain land polygons.
W=2880
m=Image.new('L',(W,W//2),0);dr=ImageDraw.Draw(m)
for f in json.loads((D/'ne_110m_land.geojson').read_bytes())['features']:
 geo=f['geometry']
 for poly in ([geo['coordinates']] if geo['type']=='Polygon' else geo['coordinates']):
  for j,ring in enumerate(poly):dr.polygon([((lo+180)*8,(90-la)*8) for lo,la in ring],fill=(255 if j==0 else 0))
size=1664;R=674;O=size/2
y,x=np.mgrid[0:size,0:size].astype('float32');x=(x-O)/R;y=(y-O)/R
r=np.hypot(x,y)
inrim=np.exp(-abs(r-1)*15)
haze=np.exp(-abs(r-1)*8)
tint=np.clip(.52-.4*y-.32*x,0,1)
alpha=np.where(r<=1,255,235*haze*tint)
s=np.stack([np.where(r<1,12+11*tint+25*inrim*tint,36+38*inrim),np.where(r<=1,22+35*tint+78*inrim*tint,87+72*inrim),np.where(r<=1,52+76*tint+104*inrim*tint,235),alpha],-1)
globe=Image.fromarray(np.clip(s,0,255).astype('uint8'))
draw=ImageDraw.Draw(globe,'RGBA')
lon0,lat0=np.radians([-84,30])
def project(lon,lat):
 a,b=np.radians([lon,lat])
 x=np.cos(b)*np.sin(a-lon0)
 y=-np.cos(lat0)*np.sin(b)+np.sin(lat0)*np.cos(b)*np.cos(a-lon0)
 z=np.sin(lat0)*np.sin(b)+np.cos(lat0)*np.cos(b)*np.cos(a-lon0)
 return (O+R*(x*.96+y*.28),O+R*(y*.96-x*.28)) if z>=0 else None
overlay=Image.new('RGBA',globe.size)
draw=ImageDraw.Draw(overlay)
for pts in [[project(l,b) for l in range(-180,181)] for b in range(-75,90,15)]+[[project(a,l) for l in range(-90,91)] for a in range(-180,180,20)]:
 for a,b in zip(pts[:-1],pts[1:]):
  if a and b:draw.line([a,b],(107,164,255,58),2)
globe=Image.alpha_composite(globe,overlay);draw=ImageDraw.Draw(globe)
for iy,yy in enumerate(np.arange(-.999,1,.017)):
 for xx in np.arange(-.999+(iy%2)*.0098,1,.0196):
  if xx**2+yy**2>.997:continue
  X=xx*.96-yy*.28;Y=-yy*.96-xx*.28
  c=math.asin(math.sqrt(X*X+Y*Y))
  lat=math.asin(math.cos(c)*math.sin(lat0)+Y*math.cos(lat0))
  lon=lon0+math.atan2(X,(math.cos(c)*math.cos(lat0)-Y*math.sin(lat0)))
  if m.getpixel((int((math.degrees(lon)+180)*8)%W,int((90-math.degrees(lat))*8)))<128:continue
  u=O+R*xx;v=O+R*yy
  t=max(.06,min(1,.63-.34*yy+.26*xx));rad=3.9+1.2*t
  draw.ellipse((u-rad,v-rad,u+rad,v+rad),fill=(int(48+58*t),int(64+129*t),int(116+139*t),255))
draw.ellipse((O-R,O-R,O+R,O+R),outline=(91,158,251,230),width=3)
print('NY',project(-74,40.7))
globe.resize((1050,1050),Image.Resampling.LANCZOS).save(D/'globe.png')
