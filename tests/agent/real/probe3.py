import sys; sys.argv=[sys.argv[0],sys.argv[1],'/dev/null']; src=open('probe.py').read().split("print('same root")[0]; exec(src)
import uuid
def nodes(t,root):
    ms,_,d=call('POST','/accessibility/snapshot',{'scope':{'type':'root','root_id':root},'view':'tree','retain':True,'max_nodes':5000,'max_depth':40},t); return ms,d['data']['state']
for name,act in (('Note','set_text'),('Save vitals','press')):
  xs=[]
  for i in range(6):
    ms,s=nodes('act',a); n=[x for x in s['outline'] if x['name'].get('value')==name and act in x['actions']][0]
    b={'state_id':s['header']['state_id'],'idempotency_key':str(uuid.uuid4()),'deadline_ms':10000,'actions':[{'action':act,'target':{'ref':n['ref']},**({'text':f'v{i}'} if act=='set_text' else {})}]}
    m,_,d=call('POST','/actions',b,'act'); r=d['data']['results'][0] if d['ok'] else d; xs.append(m)
    if i==0: print(json.dumps({k:r.get(k) for k in('execution','cleanup','dispatched')})[:420])
  print(act,f'{st.median(xs):.0f} ms ({min(xs):.0f}-{max(xs):.0f})')
