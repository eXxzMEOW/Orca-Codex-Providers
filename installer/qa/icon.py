from PIL import Image, ImageDraw
from pathlib import Path
base=Path(__file__).resolve().parent.parent
S=24
image=Image.new('RGBA',(56*S,56*S))
draw=ImageDraw.Draw(image)
draw.rounded_rectangle((S,S,55*S-1,55*S-1),radius=13*S,fill='#12354A')
for end_y in (17,39):
    pts=[(17*S,28*S)]
    for i in range(61):
        t=i/60
        s=1-t
        x=22*s**3+3*31*t*s*s+3*27*t*t*s+36*t**3
        y=28*s**3+3*28*t*s*s+3*end_y*t*t*s+end_y*t**3
        pts.append((round(x*S),round(y*S)))
    pts.append((38*S,end_y*S))
    draw.line(pts,fill='#F0FBFF',width=4*S,joint='curve')
for x,y,fill in ((17,28,'white'),(38,17,'#5EEAD0'),(38,39,'#5EEAD0')):
    r=5.7
    draw.ellipse(tuple(round(v*S) for v in (x-r,y-r,x+r,y+r)),fill=fill)
image.resize((256,256),Image.Resampling.LANCZOS).save(base/'setup.ico', sizes=[(i,i) for i in (16,20,24,32,40,48,64,96,128,256)])
