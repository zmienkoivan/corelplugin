import argparse
import json
import sys
from pathlib import Path


def main(argv=None):
    for stream in (sys.stdout, sys.stderr):
        if stream is not None and hasattr(stream, 'reconfigure'):
            stream.reconfigure(encoding='utf-8', errors='replace')
    parser=argparse.ArgumentParser(description='Векторный принт по размерным лекалам, без платных генераций')
    sub=parser.add_subparsers(dest='command',required=True)
    build_parser=sub.add_parser('build')
    build_parser.add_argument('--source',type=Path,required=True)
    build_parser.add_argument('--output',type=Path,required=True)
    build_parser.add_argument('--method',choices=('graded','semantic','both'),default='both')
    build_parser.add_argument('--sizes',default='all')
    build_parser.add_argument('--design',type=Path)
    build_parser.add_argument('--profile',type=Path)
    build_parser.add_argument('--grid-mm',type=float,default=1.5)
    build_parser.add_argument('--preview-width',type=int,default=800)
    args=parser.parse_args(argv)
    if args.command=='build':
        if not .5<=args.grid_mm<=4 or not 300<=args.preview_width<=2400:parser.error('Invalid grid/preview budget')
        from .pipeline import build
        result=build(args.source,args.output,args.method,args.sizes,args.design,args.profile,args.grid_mm,args.preview_width)
        print(json.dumps({'completed':result['completed'],'output':result['output'],'sizes':result['sizes'],'builds':len(result['builds'])},ensure_ascii=False))


if __name__=='__main__':main()
