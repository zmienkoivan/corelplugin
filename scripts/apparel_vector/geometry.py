"""Millimetre geometry used by both rendering methods; no CAD/UI automation."""
import math
import numpy as np
from scipy.spatial import cKDTree
from shapely.geometry import Polygon, LineString, Point


def bezier(control, t):
    t = np.asarray(t, dtype=float); u = 1 - t
    c = np.asarray(control, dtype=float)
    return u[..., None] ** 3 * c[0] + 3 * (u*u*t)[..., None] * c[1] + 3 * (u*t*t)[..., None] * c[2] + t[..., None] ** 3 * c[3]


def derivative(control, t):
    t = np.asarray(t, dtype=float); u = 1 - t; c = np.asarray(control)
    return 3 * (u*u)[..., None] * (c[1]-c[0]) + 6 * (u*t)[..., None] * (c[2]-c[1]) + 3 * (t*t)[..., None] * (c[3]-c[2])


def controls(segment):
    return np.asarray([segment[k] for k in ("start", "control1", "control2", "end")], dtype=float)


def contour_points(contour, step=.7):
    output = []
    for segment in contour["segments"]:
        c = controls(segment)
        count = max(3, int(math.ceil(np.linalg.norm(np.diff(c, axis=0), axis=1).sum() / step)))
        output.extend(bezier(c, np.linspace(0, 1, count, endpoint=False)).tolist())
    return np.asarray(output)


def polygon_for(contour, step=.7):
    polygon = Polygon(contour_points(contour, step))
    if not polygon.is_valid or polygon.area <= 100:
        raise ValueError("Invalid source pattern polygon; refusing an automatic geometry repair")
    return polygon


def bounds_for(contour):
    p = contour_points(contour)
    return [float(p[:,0].min()), float(p[:,1].min()), float(p[:,0].max()), float(p[:,1].max())]


class ArcPath:
    def __init__(self, contour, path, sample_step=.65):
        points = np.asarray(contour["points"]); n = len(points)
        self.orientation = 1 if np.sum(points[:,0]*np.roll(points[:,1],-1)-points[:,1]*np.roll(points[:,0],-1)) > 0 else -1
        self.direction = int(path["direction"])
        if self.direction not in (-1, 1): raise ValueError("Seam path direction must be +1 or -1")
        edges = {s["sourceStartIndex"]: controls(s) for s in contour["segments"]}
        current, finish = int(path["start_vertex"]), int(path["end_vertex"])
        if current == finish: raise ValueError("Full closed perimeters cannot be an implicit seam path")
        self.curves = []; self.lut = []; lengths = [0.]
        for _ in range(n):
            edge = current if self.direction == 1 else (current - 1) % n
            c = edges[edge]
            if self.direction == -1: c = c[::-1]
            t = np.linspace(0, 1, 513)
            p = bezier(c, t); s = np.r_[0., np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]
            self.curves.append(c); self.lut.append((t, s)); lengths.append(lengths[-1]+s[-1])
            current = (current+self.direction)%n
            if current == finish: break
        else: raise ValueError("Seam endpoint not reached")
        self.lengths = np.asarray(lengths); self.length = float(lengths[-1])
        if self.length < 1: raise ValueError("Seam path is too short")
        count = max(3, int(math.ceil(self.length/sample_step))+1)
        self.fractions = np.linspace(0,1,count)
        self.samples, _ = self.evaluate(self.fractions)
        self.tree = cKDTree(self.samples)

    def evaluate(self, fractions):
        f = np.atleast_1d(np.asarray(fractions, dtype=float))
        s = np.clip(f,0,1)*self.length
        indices = np.clip(np.searchsorted(self.lengths,s,side="right")-1,0,len(self.curves)-1)
        p = np.zeros((len(f),2)); tangent = p.copy()
        for i in np.unique(indices):
            selected = indices == i
            t = np.interp(s[selected]-self.lengths[i],self.lut[i][1],self.lut[i][0])
            p[selected] = bezier(self.curves[i],t)
            d = derivative(self.curves[i],t)
            # A mathematically smooth source curve can have a zero endpoint
            # derivative. Its nearby chord gives the same limiting direction.
            zero = np.linalg.norm(d,axis=1)<1e-10
            if np.any(zero):
                t0=np.maximum(0,t[zero]-1e-5);t1=np.minimum(1,t[zero]+1e-5)
                d[zero]=bezier(self.curves[i],t1)-bezier(self.curves[i],t0)
            tangent[selected]=d/np.maximum(np.linalg.norm(d,axis=1)[:,None],1e-12)
        return p,tangent

    def project(self, xy):
        xy=np.asarray(xy,dtype=float)
        _,nearest=self.tree.query(xy)
        candidates=np.stack([np.clip(nearest-1,0,len(self.samples)-2),np.clip(nearest,0,len(self.samples)-2)],axis=1)
        a=self.samples[candidates];b=self.samples[candidates+1];d=b-a
        t=np.clip(np.sum((xy[:,None,:]-a)*d,axis=2)/np.maximum(np.sum(d*d,axis=2),1e-20),0,1)
        p=a+t[...,None]*d;distance=np.linalg.norm(xy[:,None,:]-p,axis=2)
        best=np.argmin(distance,axis=1);rows=np.arange(len(xy));index=candidates[rows,best]
        frac=self.fractions[index]+t[rows,best]*(self.fractions[index+1]-self.fractions[index])
        return frac,p[rows,best],distance[rows,best]


class SeamSide:
    def __init__(self, piece, path, knots, side, pair_id):
        self.piece=piece;self.piece_id=path["piece"];self.pair_id=pair_id;self.side=side
        self.arc=ArcPath(piece["stitch"],path)
        self.common=np.asarray([(k["a_fraction"]+k["b_fraction"])*.5 for k in knots])
        self.local=np.asarray([k[side+"_fraction"] for k in knots])
        if self.common[0]>1e-8 or self.common[-1]<1-1e-8 or np.any(np.diff(self.common)<=0) or np.any(np.diff(self.local)<=0):
            raise ValueError("Seam knots must span0..1 monotonically on both sides")

    def point(self,u):
        p,t=self.arc.evaluate(np.interp(np.atleast_1d(u),self.common,self.local))
        n=self.arc.orientation*self.arc.direction*np.c_[t[:,1],-t[:,0]]
        return p,t,n

    def project(self,points):
        fraction,p,distance=self.arc.project(points)
        return np.interp(fraction,self.local,self.common),p,distance


def ray_to_cut(point,normal,cut_polygon):
    point=np.asarray(point);normal=np.asarray(normal)
    hit=cut_polygon.boundary.intersection(LineString([point,point+normal*2000]))
    candidates=[]
    def visit(geometry):
        if geometry.is_empty:return
        if geometry.geom_type=="Point":candidates.append(np.array(geometry.coords[0]))
        elif hasattr(geometry,"geoms"):
            for child in geometry.geoms:visit(child)
        elif geometry.geom_type=="LineString":candidates.extend(np.asarray(geometry.coords))
    visit(hit)
    positive=[(float(np.dot(p-point,normal)),p) for p in candidates if np.dot(p-point,normal)>1e-5]
    if not positive:raise ValueError("Outward seam normal does not intersect its cut outline")
    length,p=min(positive,key=lambda pair:pair[0])
    if length>60:raise ValueError("Seam allowance ray exceeds60mm; inspect source seam mapping")
    return p,length


def smoothstep(t):
    t=np.clip(t,0,1)
    return t*t*t*(10+t*(-15+6*t))


def curve_svg(contour):
    first=contour["segments"][0]["start"]
    text=[f"M{first[0]:.6f},{first[1]:.6f}"]
    for s in contour["segments"]:
        text.append("C"+" ".join(f"{s[k][0]:.6f},{s[k][1]:.6f}" for k in ("control1","control2","end")))
    return " ".join(text)+" Z"


def points_svg(points,closed=False):
    p=np.asarray(points)
    if len(p)<2:return ""
    return "M"+" L".join(f"{v[0]:.5f},{v[1]:.5f}" for v in p)+( " Z" if closed else "")


def polygon_svg(polygon):
    parts=[]
    polygons=[polygon] if polygon.geom_type=="Polygon" else list(polygon.geoms)
    for p in polygons:
        parts.append(points_svg(p.exterior.coords,True))
        parts.extend(points_svg(ring.coords,True) for ring in p.interiors)
    return " ".join(parts)
