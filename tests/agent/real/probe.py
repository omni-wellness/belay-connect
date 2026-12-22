import json,ssl,sys,time,urllib.request,statistics as st
C=ssl._create_unverified_context(); port=sys.argv[1]
def call(m,p,b=None,t='obs'):
    r=urllib.request.Request(f'https://localhost:{port}{p}',method=m,data=json.dumps(b).encode() if b is not None else None,headers={'Authorization':'Bearer '+t,'Content-Type':'application/json'})
    t0=time.perf_counter()
    try: x=urllib.request.urlopen(r,context=C); raw=x.read(); 
    except urllib.error.HTTPError as e: raw=e.read()
    return (time.perf_counter()-t0)*1000,len(raw),json.loads(raw)
o=call('GET','/accessibility/windows?limit=200')[2]['data']['roots'][0]['root_id']; a=call('GET','/accessibility/windows?limit=200',t='act')[2]['data']['roots'][0]['root_id']
print('same root id for both principals:',o==a)
r=call('POST','/accessibility/snapshot',{'scope':{'type':'root','root_id':o},'view':'tree','retain':True},'act')[2]; print('act principal on obs root:',r['ok'],(r.get('error') or {}).get('code'))
def bench(name,f,n=8):
    x=[f() for _ in range(n)]; ms=[i[0] for i in x]; d=x[-1][2]; s=(d.get('data') or {}).get('state') or {}
    print(f"{name:46s} median {st.median(ms):7.0f} ms  range {min(ms):.0f}-{max(ms):.0f}  {x[-1][1]//1024:5d} KB  nodes {len(s.get('outline',[]))} {s.get('truncation')and s['truncation']['truncated']} {'' if d['ok'] else d['error']['code']+str(d['error'].get('details'))[:200]}")
    return d
bench('windows',lambda:call('GET','/accessibility/windows?limit=200'))
def snap(**k):
    t=k.pop('t','obs'); return lambda:call('POST','/accessibility/snapshot',{'scope':{'type':'root','root_id':o},'view':'tree','retain':True,'max_nodes':2000,'max_depth':40,'deadline_ms':10000,**k},t)
full=bench('snapshot as shipped (tree, 2000)',snap()); bench('  description 0, context 0',snap(description_limit=0,context_name_limit=0)); bench('  actionable view',snap(view='actionable')); bench('  max_nodes 400',snap(max_nodes=400)); bench('  max_nodes 5000',snap(max_nodes=5000)); bench('  query Note',snap(query='Note')); bench('  retain false',snap(retain=False))
json.dump(full,open(sys.argv[2],'w'))
