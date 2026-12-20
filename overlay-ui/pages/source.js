// ChaosBot's optional mascot is a separate layer; it cannot supply or duplicate our widgets.
let companion, checking=false, failures=0;
async function check(){
  if(checking)return;
  checking=true;
  try{
    const res=await fetch('/api/status',{cache:'no-store'});
    if(res.ok===false)throw new Error('status');
    const s=await res.json();
    failures=0;
    if(!s.companion){companion?.remove();companion=null;return;}
    // A running bot may not have synced its optional mascot page yet.
    if(!companion){
      const page=await fetch('/companion/',{cache:'no-store'});
      if(!page.ok)return;
      companion=document.createElement('iframe');companion.src='/companion/';companion.title='ChaosBot';document.body.append(companion);
    }
  }catch{
    if(++failures>=3){companion?.remove();companion=null;}
  }finally{checking=false;}
}
check();setInterval(check,3000);
