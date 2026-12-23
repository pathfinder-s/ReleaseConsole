// 仅供交互评审。?stage=release-logs&variant=A/B/C 对比三种发版总览，所有状态均使用示例数据。
function createReleaseLogPrototype(ui){
 const {args,icon,encoded,esc,btn,row}=ui;
 const $=s=>document.querySelector(s);
 const views={A:'逐台进度',B:'阶段对照',C:'异常优先'};
 const scenes={
  backup:'备份中',pick:'选择文件',ready:'生成完成',backupError:'备份失败',
  deploy:'逐台发版',paused:'已暂停',error:'启动验证失败',versionError:'版本写入失败',done:'发版完成'
 };
 const servers=Array.from({length:7},(_,i)=>'MES-PRD-0'+(i+1));
 const jars=['mes-core.jar','mes-comm.jar','mes-invm.jar','mes-wipm.jar','mes-ordm.jar','mes-rcpm.jar','mes-wafm.jar'];
 const phases=['停服','上传','启动','验证'];
 const stepIcons={ok:'Check',live:'CircleDot',bad:'CircleAlert',hold:'CirclePause',info:'PackageOpen',skip:'Minus'};
 const viewKeys=Object.keys(views);
 let variant=Object.hasOwn(views,args.get('variant'))?args.get('variant'):'A';
 let scene=Object.hasOwn(scenes,args.get('scene'))?args.get('scene'):'deploy';
 let timeline=[],index=0,baseLength=0,active=false,timer=null,pauseRequested=false;
 let targetVersion,originalVersion,packageCount,runId=0;
 const frame=()=>timeline[index];

 // 只构造在该时刻已经确定的结果。每个 key 对应一行，传输过程更新当前文件名。
 function sequence(mode,startAt,includePack){
  const frames=[],rows=new Map(),batch=++runId;
  let time=startAt,started=time,completed=0;
  let phase=includePack?'packing':'deploy';
  function put(key,label,text,state='ok',extra={}){
   const at=rows.get(key)?.at??time;
   rows.set(key,{at,key:batch+'-'+key,label,text,state,...extra});
  }
  function heading(key,title,text,state,iconName){
   put(key,title,text,state,{heading:true,icon:iconName});
  }
  function take(marker,caption,detail='',extra={}){
   frames.push({marker,phase,completed,caption,detail,rows:[...rows.values()],at:time,
    remote:originalVersion,elapsed:time-started,...extra});
   time++;
  }
  const pack=(text,state='live')=>heading('pack','替换生成',text,state,'Package');
  const deploy=(text,state='live')=>heading('deploy','执行发版',text,state,'Rocket');
  const files=ui.files;
  const allJars=[...new Set([...jars,...files[1]])];
  if(includePack){
   pack('备份中');
   put('backup','旧包备份','','live');
   take('zip','备份前端 ZIP',servers[0]);
   for(let n=0;n<jars.length;n++){
    take(n===3?'backup':'download','备份后端 JAR',`${servers[0]} · ${n+1}/${jars.length}`);
    if(n===3&&mode==='backupError'){
     phase='built';
     pack('备份失败 · 未生成发布包','bad');
     put('backup','旧包备份',`${servers[0]} · ${jars[n]} 下载超时`,'bad');
     take('backupError','备份失败','未进入文件替换',{failed:true});
     return frames;
    }
   }
   put('backup','旧包备份','');
   pack('核对文件');
   put('pick','文件选择','','live');
   take('scan','核对本地文件');
   put('pick','文件选择','','hold');
   pack('等待选择','hold');
   take('pick','等待确认替换文件','前端 26 个 · 后端 7 个');
   put('pick','文件选择','');
   put('client','前端处理','','live');
   pack('生成中');
   take('client','正在生成前端 ZIP');
   put('client','前端处理','');
   put('server','后端处理','','live');
   take('server','正在整理后端 JAR');
   put('server','后端处理','');
   pack('发布包已就绪','ok');
   phase='ready';
   take('ready','发布包已就绪','等待确认发版');
   if(['backup','pick','ready'].includes(mode))return frames;
  }
  phase='deploy';
  started=time;
  const count=includePack?allJars.length:packageCount;
  deploy('0 / 7 台已验证');
  put('scope','发布范围','生产环境','info');
  for(const [i,name] of servers.entries()){
   function server(stage,text,state='live'){
    put(name,name,text,state,{stage,server:true});
   }
   function step(stage,message,marker='running'){
    server(stage,message);
    take(marker,name,message,{stage});
   }
   step(0,'正在停止 mes-server');
   step(0,'等待服务停止');
   step(1,'已停服 · 正在上传 PlantUMesClient.ZIP');
   for(let j=0;j<count;j++){
    const file=allJars[j]||'mes-extra.jar';
    step(1,`已停服 · 正在上传 JAR ${j+1}/${count}　${file}`,i===3&&j===3?'deploy':'upload');
   }
   step(2,'文件已上传 · 正在启动 mes-server');
   step(2,'等待服务启动稳定');
   step(3,'正在验证 mes-server 运行状态');
   if(i===3&&mode==='error'){
    server(3,'启动验证失败 · mes-server 未运行 (inactive)','bad');
    deploy('3 台已验证 · 1 台失败 · 3 台未发布','bad');
    put('blocked','后续处理','MES-PRD-05 至 07 未发布，MES 版本未更新','hold');
    phase='ready';
    take('error','发版中断',name+' 启动验证失败',{failed:true});
    return frames;
   }
   server(3,'已部署 · 服务验证通过','ok');
   completed=i+1;
   deploy(`${completed} / 7 台已验证`);
   take('verified',name,'服务验证通过');
   if(completed<7){
    deploy(`已暂停 · ${completed} / 7 台已验证`,'hold');
    put('pause',servers[completed],'已暂停 · 继续时从本台开始','hold');
    phase='paused';
    take('paused','后续发布已暂停',`${completed} / 7 台已验证`);
    rows.delete('pause');
    phase='deploy';
    deploy(`${completed} / 7 台已验证`);
   }
  }
  deploy('7 / 7 台已验证 · 正在更新版本');
  put('version','MES 版本',`等待数据库确认　${originalVersion} → ${targetVersion}`,'live');
  take('commit','正在更新 MES 版本','7 台服务均已验证');
  if(mode==='versionError'){
   phase='ready';
   deploy('7 台已验证 · 版本更新失败','bad');
   put('version','MES 版本','数据库写入失败 · 请核对版本记录','bad');
   take('versionError','版本更新失败','服务器已部署，请核对数据库',{failed:true});
  }else{
   phase='done';
   deploy('发布完成 · 7 / 7 台已验证','ok');
   put('version','MES 版本',`${originalVersion} → ${targetVersion} · 已更新`);
   take('done','发布完成','7 台服务运行正常',{remote:targetVersion});
  }
  return frames;
 }
 function displayRows(rows){
  if(variant!=='C')return rows;
  const passed=rows.filter(r=>r.server&&r.state==='ok');
  if(passed.length<2)return rows;
  return rows.flatMap(r=>{
   if(!passed.includes(r))return [r];
   if(r!==passed[0])return [];
   return [{...r,server:false,label:'已验证',text:`${passed[0].label} 至 ${passed.at(-1).label} · ${passed.length} 台服务正常`}];
  });
 }
 function html(r,next,picked){
  const f=r.flow;
  const time=`<time>${encoded(r.time)}</time>`;
  const start=css=>`<div data-entry="${r.id}" class="flow-line ${css} ${f.state}${picked?' picked':''}">${time}`;
  if(f.heading)return start('phase-line')+
   `<span class="topic">${icon(f.icon)}${encoded(f.label)}</span><span class="duration">${encoded(f.text)}</span></div>`;
  const tail=!next?.flow||next.flow.heading?' end':'';
  let stages='';
  if(f.server&&variant==='B'){
   const cells=phases.map((name,i)=>{
    const state=i<f.stage||f.state==='ok'?'ok':i===f.stage?f.state:'skip';
    return `<span class="${state}">${icon(stepIcons[state],12)}${name}</span>`;
   });
   stages=`<span class="flow-stages">${cells.join('')}</span>`;
  }
  return start('detail-line'+tail)+`<span class="text"><span class="flow-item">
   ${icon(stepIcons[f.state],14)}<span class="flow-name">${encoded(f.label)}</span>
   <span class="flow-result">${stages}<span>${encoded(f.text)}</span></span>
  </span></span></div>`;
 }
 const bar=document.createElement('aside');
 bar.id='checks-demo';
 bar.setAttribute('aria-label','总览日志演示');
 bar.innerHTML=`
  <button data-prev title="上一种布局 (←)" aria-label="上一种布局">${icon('ChevronLeft')}</button>
  <span id="variant-name"></span>
  <button data-next title="下一种布局 (→)" aria-label="下一种布局">${icon('ChevronRight')}</button>
  <i class="vr"></i>
  <label><select aria-label="模拟场景">${Object.entries(scenes).map(([key,label])=>`<option value="${key}">${label}</option>`).join('')}</select>${icon('ChevronDown',13)}</label>
  <i class="vr"></i>
  <button data-play></button>
  <button data-restart title="从头演示" aria-label="从头演示">${icon('RotateCcw',14)}</button>`;
 $('#release-panel').append(bar);
 const select=bar.querySelector('select');
 const play=bar.querySelector('[data-play]');
 const restart=bar.querySelector('[data-restart]');
 document.title='PlantUMES 发版控制台 · 替换生成与执行发版日志';
 document.body.classList.add('release-preview');
 function save(){
  const url=new URL(location.href);
  for(const [key,value] of Object.entries({stage:'release-logs',variant,scene,theme:ui.theme}))url.searchParams.set(key,value);
  try{history.replaceState(null,'',url)}catch{}
 }
 function halt(){clearTimeout(timer);timer=null}
 function show(){
  const f=frame();
  if(f.marker==='ready')packageCount=new Set([...jars,...ui.files[1]]).size;
  ui.replace(baseLength,displayRows(f.rows),f);
 }
 function seed(){
  halt();ui.clearJob();ui.checks.detach();
  active=false;pauseRequested=false;
  baseLength=ui.base();
  ui.overview();
  originalVersion=ui.remote;
  targetVersion=ui.plan();
  packageCount=jars.length;
  timeline=sequence(scene,ui.clock+3,true);
  index=timeline.findIndex(f=>f.marker===scene&&(scene!=='paused'||f.completed===4));
  select.value=scene;
  active=true;save();show();
 }
 function delay(){
  const mark=frame().marker;
  return mark==='upload'?110:mark==='download'?240:mark==='deploy'?1500:mark==='commit'?1000:mark==='verified'?220:520;
 }
 function advance(){
  halt();
  if(['pick','ready','paused'].includes(frame().marker)||index===timeline.length-1){
   status();return;
  }
  timer=setTimeout(()=>{
   timer=null;
   index++;
   if(frame().marker==='paused'){
    if(!pauseRequested)index++;
    else pauseRequested=false;
   }
   show();
   advance();
  },delay());
  status();
 }
 function resume(){
  if(index>=timeline.length-1)return;
  if(['pick','ready','paused'].includes(frame().marker))index++;
  show();advance();
 }
 function run(pack){
  halt();ui.checks.detach();
  active=false;
  ui.overview();
  pauseRequested=false;
  baseLength=ui.length;
  if(pack)packageCount=new Set([...jars,...ui.files[1]]).size;
  originalVersion=ui.remote;targetVersion=ui.plan();
  scene=pack?'ready':'deploy';
  select.value=scene;
  timeline=sequence(scene,ui.clock+1,pack);
  active=true;index=0;
  save();show();advance();
 }
 function status(){
  $('#variant-name').textContent=variant+'  '+views[variant];
  const blocked=ui.checks.active||ui.phase==='building';
  select.disabled=play.disabled=restart.disabled=blocked;
  const f=frame();
  const ready=active&&f.marker==='ready';
  const complete=!active||(!ready&&index===timeline.length-1);
  const pausing=active&&f.phase==='paused';
  const picking=active&&f.marker==='pick';
  play.innerHTML=timer?icon('Pause',13)+'暂停演示':complete?icon('RotateCcw',13)+'重播':
   icon('Play',13)+(picking?'确认选择':pausing?'继续发版':ready?'执行发版':'继续演示');
  restart.hidden=complete;
  $('[data-act=clear]').disabled=active&&!complete;
  if(!active)return;
  const now=$('#now');
  const tint=f.failed?'danger':pausing||picking?'io':complete||ready?'net':'accent';
  const detail=pauseRequested?'本台验证通过后暂停':f.stage!=null?
   `第 ${f.completed+1} / ${servers.length} 台 · ${['停服','上传文件','启动服务','验证服务'][f.stage]}`:f.detail;
  const rail=f.phase==='deploy'||pausing?`<span class="progress">${servers.map((_,i)=>`<i class="${i<f.completed?'ok':i===f.completed&&!pausing?'live':''}"></i>`).join('')}</span>`:'';
  now.style.setProperty('--feedback',`var(--${tint})`);
  now.innerHTML=icon(f.failed?'CircleAlert':pausing||picking?'CirclePause':complete||ready?'CircleCheck':'CircleDot',17)+
   `<span class="what"><b>${esc(f.caption)}</b><span class="next">${esc(detail)}</span></span>`+rail;
  now.title=[f.caption,detail].join(' ');
  if(f.failed)$('#state').innerHTML='<i class="dot" style="background:var(--danger)"></i>失败';
  if(f.phase==='deploy'&&f.completed>=6)$('#stop').innerHTML=icon('Square',13)+'停止任务';
  if(f.phase==='deploy'&&f.completed===7)$('#stop').disabled=true;
  if(pauseRequested)$('#stop').disabled=true;
  if(picking){
   const b=$('[data-act=pack]');
   b.disabled=false;
   b.title='确认模拟替换文件';
  }else $('[data-act=pack]').removeAttribute('title');
 }
 function switchView(direction){
  variant=viewKeys[(viewKeys.indexOf(variant)+direction+viewKeys.length)%viewKeys.length];
  save();
  if(active)show();else status();
 }
 function stopTask(){
  const f=frame();
  if(f.phase==='deploy'&&f.completed<6){
   pauseRequested=true;
   if(!timer)advance();else status();
   return;
  }
  halt();
  const rows=f.rows.map(r=>{
   if(r.heading&&r.state!=='ok')return {...r,state:'hold',text:'已停止'};
   if(r.state==='live'||r.state==='hold')return {...r,state:'hold',text:'已停止 · '+r.text};
   return r;
  });
  timeline.length=index+1;
  timeline[index]={...f,phase:f.phase==='packing'?'built':'ready',marker:'stop',caption:'已停止',detail:'',rows};
  show();
 }
 function handle(k){
  if(k==='theme')queueMicrotask(save);
  if(k==='front'||k==='jar'||k==='clear-files'){active=false;status()}
  if(k==='pack'){
   if(active&&frame().marker==='pick')resume();
   else run(true);
   return true;
  }
  if(k==='go'){
   $('#popup').close();
   if(active&&index<timeline.length-1&&['paused','ready'].includes(frame().marker))resume();
   else run(false);
   return true;
  }
  if(k==='stop'&&active){stopTask();return true}
  if(k==='targets'&&active){
   const rows=servers.map(name=>{
    const r=frame().rows.find(a=>a.server&&a.label===name);
    const text=r?.text??(frame().failed?'未发布':'待发布');
    return row(name,esc(text));
   });
   ui.openPopup('本批服务器进度',rows.join(''),btn('关闭','close'),true);
   if(timer){halt();status()}
   return true;
  }
  if(['build','check','connect','service','version','reload','empty','reset'].includes(k)){
   halt();active=false;status();
  }
  return false;
 }
 bar.querySelector('[data-prev]').onclick=()=>switchView(-1);
 bar.querySelector('[data-next]').onclick=()=>switchView(1);
 select.onchange=()=>{scene=select.value;seed()};
 play.onclick=()=>{
  if(timer){halt();status();return}
  if(active&&['paused','ready'].includes(frame().marker)){$('[data-act=publish]').click();return}
  if(!active||index===timeline.length-1){
   seed();index=0;show();advance();return;
  }
  resume();
 };
 restart.onclick=()=>{seed();index=0;show();advance()};
 document.addEventListener('keydown',e=>{
  if(e.defaultPrevented||e.altKey||e.metaKey||e.ctrlKey||$('#popup').open||$('#release-panel').hidden||
     e.target.closest('input,textarea,select,[contenteditable],[role=tab]'))return;
  if(e.key==='ArrowLeft'||e.key==='ArrowRight'){
   e.preventDefault();switchView(e.key==='ArrowLeft'?-1:1);
  }
 });
 $('#target').addEventListener('input',()=>{active=false;status()},{capture:true});
 return {seed,status,html,handle};
}
