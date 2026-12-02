"""One seam-coordinate field shared by a complete garment, in local mm."""
import math
import numpy as np
from scipy.interpolate import PchipInterpolator
from scipy.optimize import brentq
from . import design
from .geometry import SeamSide, bounds_for, smoothstep


class Profile:
    def __init__(self,u,values):
        self.u=np.asarray(u);self.values=np.asarray(values)
        self.function=PchipInterpolator(self.u,self.values)

    def __call__(self,u):return self.function(np.clip(u,0,1))

    def roots(self,level):
        values=self.values-level;roots=[]
        for i in np.flatnonzero(values[:-1]*values[1:]<0):
            root=float(brentq(lambda u:float(self.function(u)-level),self.u[i],self.u[i+1],xtol=1e-13))
            if 1e-5<root<1-1e-5 and (not roots or abs(root-roots[-1])>1e-7):roots.append(root)
        return roots


class GarmentField:
    def __init__(self,size,config=None,profiles=None,inverse_warps=None,base_field=None):
        self.size=size;self.config=config or design.DEFAULT;self.pieces=size["pieces"]
        self.bounds={role:bounds_for(piece["stitch"]) for role,piece in self.pieces.items()}
        self.sides={role:[] for role in self.pieces};self.pairs={};self.profiles={}
        self.inverse_warps=inverse_warps or {};self.base_field=base_field
        endpoint_nodes={k["joint_id"] for seam in size["seams"] if seam["kind"]!="neckband_end" for k in (seam["knots"][0],seam["knots"][-1])}
        self.node_values={}
        for identifier,node in size["graph"]["nodes"].items():
            members=[member for member in node["members"] if member["piece"]!="neckband"]
            if not members:continue
            value=float(np.mean([design.piece_potential(m["piece"],np.array(m["point"]),self.bounds[m["piece"]],self.config) for m in members]))
            if identifier in endpoint_nodes:
                # Avoid an isocontour exactly at a three-way seam junction.
                lo=self.config["contour_min"];step=self.config["contour_step"]
                value=lo+(math.floor((value-lo)/step)+.5)*step
            self.node_values[identifier]=value
        for seam in size["seams"]:
            if seam["kind"]=="neckband_end":continue
            pair={side:SeamSide(self.pieces[seam[side]["piece"]],seam[side],seam["knots"],side,seam["id"]) for side in ("a","b")}
            self.pairs[seam["id"]]=pair
            if profiles is not None and seam["id"] in profiles:
                profile=profiles[seam["id"]]
            else:
                u=np.linspace(0,1,1025)
                # Ease is resolved by the original notch intervals, rather
                # than by an assumed common perimeter length.
                pa=pair["a"].point(u)[0];pb=pair["b"].point(u)[0]
                raw=(design.piece_potential(pair["a"].piece_id,pa,self.bounds[pair["a"].piece_id],self.config)+
                     design.piece_potential(pair["b"].piece_id,pb,self.bounds[pair["b"].piece_id],self.config))*.5
                v0=self.node_values[seam["knots"][0]["joint_id"]];v1=self.node_values[seam["knots"][-1]["joint_id"]]
                values=raw+(v0-raw[0])*(1-smoothstep(u))+(v1-raw[-1])*smoothstep(u)
                # Endpoint derivatives vanish so incident seams agree at
                # shared physical corners without forced contour crossings.
                # Leave a short constant-colour zone at a seam junction.
                # This prevents a line being forced into a tiny three-way
                # corner where two normal corridors would overlap.
                eps=min(.2,18/min(pair['a'].arc.length,pair['b'].arc.length));remap=u.copy()
                for end in (False,True):
                    q=1-u if end else u
                    value=q.copy();value[q<eps]=0
                    mid=(q>=eps)&(q<2*eps);t=(q[mid]-eps)/eps
                    value[mid]=2*eps*(-1.5*t**3+2.5*t**2)
                    select=q<2*eps
                    remap[select]=1-value[select] if end else value[select]
                values=np.interp(remap,u,values)
                profile=Profile(u,values)
            self.profiles[seam["id"]]=profile
            for side in pair.values():self.sides[side.piece_id].append(side)

    def interior(self,role,points):
        if self.base_field is not None and role in self.inverse_warps:
            return self.base_field.evaluate(role,self.inverse_warps[role].transform_array(points))
        return design.piece_potential(role,points,self.bounds[role],self.config)

    def evaluate(self,role,points):
        points=np.asarray(points,dtype=float)
        if role=="neckband":return np.ones(len(points))
        baseline=self.interior(role,points)
        band=float(self.config["normal_band_mm"]);transition=float(self.config["transition_band_mm"])
        nearest=np.full(len(points),np.inf);near_values=baseline.copy()
        for side in self.sides[role]:
            u,projection,distance=side.project(points)
            values=self.profiles[side.pair_id](u)
            active=distance<nearest
            nearest[active]=distance[active];near_values[active]=values[active]
        # Inside the normal corridor there is no interior-image contribution:
        # even a small blend would displace a shallow contour crossing by
        # centimetres. Incident endpoint plateaus keep corner partitions equal.
        gate=1-smoothstep((nearest-band)/transition)
        result=gate*near_values+(1-gate)*baseline
        return result

    def export_profiles(self):
        return {key:{"u":p.u.tolist(),"values":p.values.tolist()} for key,p in self.profiles.items()}
