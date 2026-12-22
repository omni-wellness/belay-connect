import sys; sys.argv=[sys.argv[0],sys.argv[1],'/dev/null']; src=open('probe.py').read().split("print('same root")[0]; exec(src)
def snap(t='obs',root=o,**k): return call('POST','/accessibility/snapshot',{'scope':{'type':'root','root_id':root},'view':'tree','retain':True,'max_nodes':2000,'max_depth':40,**k},t)
ms,kb,d=snap(); s=d['data']['state']; print('retained',s['counts'],s['truncation'],len(s['outline'])); sid=s['header']['state_id']; root=s['outline'][0]['ref']
print('nodes with retained children not returned:',sum(1 for n in s['outline'] if n['has_retained_children'] and len(n['returned_child_refs'])<n['child_count']))
ms,kb,d=snap(retain=False); e=d['data']['export']; print('export',e['counts'],e['truncation'],len(e['outline']))
for kw in ({},{'depth':64}, {'depth':10}):
    cur=None; tot=0; pages=0; t=0; seen=set()
    while True:
        b={'state_id':sid,'ref':root,'max_nodes':200,**kw}
        if cur: b['cursor']=cur
        ms,kb,d=call('POST','/accessibility/expand',b)
        if not d['ok']: print(kw,d['error']['code'],str(d['error'])[:300]); break
        pages+=1; t+=ms; tot+=len(d['data']['nodes']); seen|={n['ref'] for n in d['data']['nodes']}; p=d['data']['page']
        if p['complete']: print('expand',kw,'pages',pages,'nodes',tot,'unique',len(seen),f'{t:.0f} ms',p); break
        cur=p['next_cursor']
ms,kb,d=call('POST','/accessibility/search',{'state_id':sid,'query':'Result 39','limit':200}); print('search',f'{ms:.0f}ms',d['ok'] and (len(d['data']['matches']),d['data']['page']))
print([ (r['root_id'][:12],r['pid'],r['title'],r['bounds']) for r in call('GET','/accessibility/windows?limit=200')[2]['data']['roots']],call('GET','/accessibility/windows?limit=200')[2]['data']['roots'][0]['root_id']==o)
