// 交互原型。?variant=A/B/C 对比逐台记录、合并快项、节点进度，所有数据均为模拟。
// 时间单位为 0.1 秒。测试连接遇错即停，服务状态即使发现异常也会继续检查。
function createChecksPrototype({args,icon,encoded,tm,drawLogs,render,createRecord,updateTime,recordAt,embedded}){
 const $=s=>document.querySelector(s);
 const operations={
  check:['环境检查','ClipboardCheck'],
  connect:['测试连接','Cable'],
  service:['服务状态','Activity'],
  version:['刷新版本','RefreshCw']
 };
 const variants={A:'逐台记录',B:'合并快项',C:'节点进度'};
 const servers=Array.from({length:7},(_,i)=>'MES-PRD-0'+(i+1));
 const slowThreshold=30;
 let variant=!embedded&&Object.hasOwn(variants,args.get('variant'))?args.get('variant'):'A';
 let scenario=['fast','fail'].includes(args.get('scenario'))?args.get('scenario'):'slow';
 let current=null,timer=null;

 function makeRun(kind,scene,replace){
  const {record,clock,local,remote}=createRecord(operations[kind][0],replace);
  const list=[];
  const slow=scene==='slow',fail=scene==='fail';
  let end=0;
  function item(name,steps,result,error=false){
   const start=end;
   for(const step of steps){
    step.start=end;
    end+=step.duration;
    step.end=end;
   }
   list.push({name,start,end,steps,result,error,server:servers.includes(name)});
  }
  const step=(label,duration,prefix='')=>({label,duration,prefix});
  if(kind==='check'){
   item('MSBuild',[step('读取版本',6)],'可用');
   item('JDK',[step('检查 Java 编译器',7)],'符合 Java 10+ 要求');
   item('Maven',[step('读取 Maven 版本',slow?65:11)],fail?'Maven 使用的 Java 版本低于 10':'可用',fail);
   if(!fail)item('工程文件',[step('检查前后端工程',4)],'前端解决方案、后端 POM 均存在');
  }else if(kind==='version'){
   item('本地客户端',[step('读取版本文件',5)],local);
   item('服务器 MES',[step('等待数据库返回版本',slow?65:10)],fail?'数据库查询超时':remote,fail);
  }else{
   if(kind==='connect')item('数据库',[step('连接数据库并读取版本',4)],'连接正常');
   for(let i=0;i<servers.length;i++){
    const name=servers[i],fourth=i===3;
    const cost=[4,6,3,5,5,4,7][i];
    if(kind==='connect'){
     if(fail&&fourth){
      item(name,[step('等待 SSH 连接',100)],'SSH 连接超时，未检查服务',true);
      break;
     }
     item(name,[step('等待 SSH 连接',cost),
      step('等待服务响应',slow&&fourth?114:4,'SSH 正常')],'SSH 正常 · 服务运行中');
    }else{
     if(fail&&fourth){
      item(name,[step('等待服务响应',6),step('读取异常详情',9,'服务未运行')],'mes-server 未运行 (inactive)',true);
     }else item(name,[step('等待服务响应',slow&&fourth?114:cost+2)],'mes-server 运行中');
    }
   }
  }
  const run={kind,list,clock,end,at:0,record,expanded:false,focus:null};
  record.run=run;
  return run;
 }

 function describe(run){
  const {kind,list,at,stopped}=run;
  const multi=kind==='connect'||kind==='service';
  const total=multi?servers.length:kind==='check'?4:2;
  const items=list.filter(i=>i.start<=at).map(i=>{
   const step=i.steps.find(s=>at<s.end);
   const state=step?(stopped?'stopped':'live'):(i.error?'bad':'ok');
   const spent=Math.min(i.end,at)-i.start;
   const result=step?[step.prefix,step.label,stopped?'已停止':''].filter(Boolean).join(' · '):i.result;
   return {...i,state,spent,result,time:tm(run.clock+Math.floor(i.start/10))};
  });
  const units=multi?items.filter(i=>i.server):items;
  const failed=units.filter(i=>i.state==='bad').length;
  const passed=units.filter(i=>i.state==='ok').length;
  const live=items.find(i=>i.state==='live');
  const pending=total-units.length;
  const unit=multi?'台':'项';
  const summary=[];
  if(stopped)summary.push('已停止');
  if(!live||passed)summary.push(passed+' '+unit+(kind==='service'?'正常':'通过'));
  if(failed)summary.push(failed+' '+unit+(kind==='service'?'异常':'失败'));
  if(live)summary.push(multi&&!live.server?'正在检查数据库':'1 '+unit+'检查中');
  if(pending)summary.push(pending+' '+unit+(live?'待检查':'未检查'));
  return {kind,multi,items,units,live,failed,summary:summary.join('　'),stopped};
 }

 function sync(run){
  const v=describe(run);
  run.view=v;
  run.record.text=v.summary+'\n'+v.items.map(itemText).join('\n');
  updateTime(run.clock,Math.floor(run.at/10));
 }

 function move(to,tick=false){
  const previous=current.view?.live;
  current.at=Math.min(to,current.end);
  sync(current);
  const live=current.view.live;
  if(!live)pause();
  if(tick&&live&&live.name===previous.name&&live.result===previous.result)return;
  render();
 }
 function pause(){
  clearInterval(timer);
  timer=null;
 }
 function play(){
  current.preview=false;
  const anchor=performance.now(),from=current.at;
  timer=setInterval(()=>{
   // 仅在切换检查项或计时数字变化时刷新，不按轮询次数追加日志。
   const to=from+Math.floor((performance.now()-anchor)/100);
   const live=current.view.live;
   const step=live.steps.find(s=>s.end>current.at);
   if(to>=step.end || Math.floor(to/10)!==Math.floor(current.at/10))move(to,true);
  },100);
  render();
 }
 function stop(){
  pause();
  current.preview=false;
  current.stopped=true;
  move(current.at);
 }
 function detach(){
  pause();
  current=null;
 }
 function start(kind,preview=false){
  const replace=!!current&&(preview||current.preview||current.view.live);
  pause();
  current=makeRun(kind,scenario,replace?current.record:null);
  current.preview=preview;
  saveView();
  const wait=current.list.flatMap(i=>i.steps).find(step=>step.duration>=slowThreshold);
  move(preview?(scenario==='slow'&&wait?wait.start+Math.min(80,wait.duration-10):current.end):0);
  if(!preview)play();
 }
 function seed(){
  const initial=Object.hasOwn(operations,args.get('action'))?args.get('action'):'connect';
  if(initial!=='check'){
   const previous=makeRun('check','fast');
   previous.at=previous.end;
   sync(previous);
  }
  start(initial,true);
 }
 const glyph={ok:'Check',live:'CircleDot',bad:'CircleX',stopped:'CircleStop',idle:'Minus'};
 function line(item){
  const {name,state,time,result}=item;
  return `<div class="op-line ${state}" data-item="${name}">
   <time>${encoded(time)}</time>
   <div class="op-row">
    ${icon(glyph[state],14)}
    <span class="op-name">${encoded(name)}</span>
    <span class="op-result">${encoded(result)}</span>
   </div></div>`;
 }

 // A 每台只占一行，同一行先显示 SSH，再显示等待及最终服务状态。
 function matchingItems(run){
  const term=$('#search').value.trim().toLowerCase();
  const {items,summary}=run.view;
  if(!term||[run.record.time,run.record.cat,summary].join(' ').toLowerCase().includes(term))return items;
  return items.filter(i=>itemText(i).toLowerCase().includes(term));
 }
 function byServer(run){return matchingItems(run).map(line).join('')}
 // B 快速通过的机器合并为一行。慢项和错误始终保留。
 function compact(run){
  const {items,units}=run.view;
  const quick=units.filter(i=>i.state==='ok'&&i.spent<slowThreshold);
  const database=items.filter(i=>!i.server).map(line).join('');
  if(quick.length<2)return byServer(run);
  const toggle=`<div class="op-line">
   <time>${quick.at(-1).time}</time><div class="op-row op-summary">
    ${icon('Check',14)}<span>${quick.length} 台快速通过</span>
    <button data-expand aria-expanded="${run.expanded}">${run.expanded?'收起':'查看明细'}${icon(run.expanded?'ChevronUp':'ChevronDown',13)}</button>
   </div></div>`;
  return database+toggle+units.filter(i=>run.expanded||!quick.includes(i)).map(line).join('');
 }
 // C 横向显示整批服务器。可以点任意已检查节点查看结果，异常始终单列。
 function nodes(run){
  const {items,units,live}=run.view;
  const database=items.filter(i=>!i.server).map(line).join('');
  const focused=units.find(i=>i.name===run.focus) || units.at(-1);
  const track=servers.map((name,i)=>{
   const item=units[i],state=item?.state||'idle';
   const title=item?`${name} · ${item.result}`:`${name} · ${live?'待检查':'未检查'}`;
   return `<button class="${state}" data-node="${i}" title="${title}" ${!item?'disabled':''}
    aria-pressed="${!!item&&focused===item}">${icon(glyph[state],13)}${name}</button>`;
  }).join('');
  const pinned=units.filter(i=>i===focused||i.state!=='ok');
  return database+`<div class="op-line"><div class="op-track">${track}</div></div>`+pinned.map(line).join('');
 }
 const layouts={A:byServer,B:compact,C:nodes};
 function html(record,picked){
  const {run,id,time,cat}=record;
  const {live,failed,stopped,multi,summary}=run.view;
  const state=stopped?'stopped':failed?'bad':live?'live':'ok';
  const search=$('#search').value.trim();
  const layout=!multi||search?byServer:layouts[variant];
  const body=layout(run);
  const selection=run.selection;
  return `<section class="op-group${picked&&!selection?' picked':''}" data-entry="${id}">
   <div class="op-heading ${state}">
    <time>${encoded(time)}</time>
    <span class="topic">${icon(operations[run.kind][1],16)}${encoded(cat)}</span>
    <span class="op-count">${encoded(summary)}</span>
   </div>
   ${picked&&selection?body.replace('data-item="'+selection+'"','data-item="'+selection+'" data-picked'):body}
  </section>`;
 }

 function itemText(i){return `[${i.time}] ${i.name}  ${i.result}`}
 function copyText(record,picked){
  const items=matchingItems(record.run);
  const selected=picked&&items.find(i=>i.name===record.run.selection);
  if(selected)return record.cat+'  '+itemText(selected);
  const heading=[record.time,record.cat,record.run.view.summary].join('  ');
  return [heading,...items.map(itemText)].join('\n');
 }
 $('#entries').addEventListener('click',e=>{
  const button=e.target.closest('button[data-expand],button[data-node]');
  if(!button)return;
  e.stopImmediatePropagation();
  const group=button.closest('[data-entry]');
  const run=recordAt(+group.dataset.entry).run;
  if(button.hasAttribute('data-expand'))run.expanded=!run.expanded;
  else run.focus=servers[+button.dataset.node];
  group.outerHTML=html(run.record,group.classList.contains('picked'));
 },true);

 // 只在交互稿中出现的回放条，切换布局时保留当前操作和进度。
 const bar=document.createElement('aside');
 bar.id='checks-demo';
 bar.setAttribute('aria-label','交互原型控制');
 bar.innerHTML=`
  <button data-prev aria-label="上一种布局" title="上一种布局 (←)">${icon('ChevronLeft')}</button>
  <span id="variant-name"></span>
  <button data-next aria-label="下一种布局" title="下一种布局 (→)">${icon('ChevronRight')}</button>
  <i class="vr"></i>
  <label><select aria-label="模拟场景">
   <option value="slow">模拟慢响应</option>
   <option value="fast">模拟正常</option>
   <option value="fail">模拟异常</option>
  </select>${icon('ChevronDown',13)}</label>
  <i class="vr"></i>
  <button data-play></button>
  <button data-restart aria-label="从头演示" title="从头演示">${icon('RotateCcw',14)}</button>`;
 if(!embedded)$('#release-panel').append(bar);
 const scene=bar.querySelector('select');
 const playback=bar.querySelector('[data-play]');
 scene.value=scenario;
 function saveView(){
  if(embedded)return;
  const url=new URL(location.href);
  url.searchParams.set('variant',variant);
  url.searchParams.set('scenario',scenario);
  url.searchParams.set('action',current?.kind||'connect');
  url.searchParams.set('theme',document.documentElement.dataset.theme);
  try{history.replaceState(null,'',url)}catch{/* 部分浏览器限制 file 地址更新 */}
 }
 function switchView(offset){
  const keys=Object.keys(variants);
  variant=keys[(keys.indexOf(variant)+offset+keys.length)%keys.length];
  bar.querySelector('#variant-name').textContent=variant+'  '+variants[variant];
  if(offset){saveView();drawLogs()}
 }
 bar.querySelector('[data-prev]').onclick=()=>switchView(-1);
 bar.querySelector('[data-next]').onclick=()=>switchView(1);
 document.addEventListener('keydown',e=>{
  if(embedded||e.defaultPrevented||e.altKey||e.metaKey||e.ctrlKey||$('#popup').open||$('#release-panel').hidden||
     e.target.closest('input,textarea,select,[contenteditable],[role=tab]'))return;
  if(e.key==='ArrowLeft'||e.key==='ArrowRight'){
   e.preventDefault();
   switchView(e.key==='ArrowLeft'?-1:1);
  }
 });
 scene.onchange=()=>{
  scenario=scene.value;
  start(current?.kind||'connect',true);
 };
 playback.onclick=()=>{
  if(timer){pause();render()}
  else if(current?.view.live)play();
  else start(current?.kind||'connect');
 };
 bar.querySelector('[data-restart]').onclick=()=>start(current?.kind||'connect');
 switchView(0);

 function renderStatus(phase){
  const busy=['building','packing','deploy','paused'].includes(phase);
  for(const b of document.querySelectorAll('.tools.checks button')){
   b.disabled=busy||!!timer;
   b.classList.toggle('op-current',!!current?.view.live&&current.kind===b.dataset.act);
  }
  for(const b of [scene,playback,bar.querySelector('[data-restart]')])b.disabled=busy;
  bar.querySelector('[data-restart]').hidden=!current?.view.live;
  playback.innerHTML=timer?icon('Pause',13)+'暂停':current?.view.live?icon('Play',13)+'继续':icon('Play',13)+'重播';
  copy.disabled=busy||!!current?.view.live;
  $('.target').disabled=busy||!!current?.view.live;
  if(!current)return;
  const {kind,view}=current;
  const {live,failed,stopped,units,multi}=view;
  const label=operations[kind][0];
  const count=multi&&live?.server?`第 ${units.length} / ${servers.length} 台`:'';
  const detail=live?`${live.name} · ${live.steps.find(s=>s.end>current.at).label}`:'';
  const status=live?label+'中':stopped?label+'已停止':failed?label+(kind==='service'?'异常':'失败'):label+'完成';
  const now=$('#now');
  now.innerHTML=icon(live?'CircleDot':stopped?'CircleStop':failed?'CircleAlert':'CircleCheck',17)+
   `<span class="what"><b>${count||status}</b><span class="next">${detail}</span></span>`;
  now.style.setProperty('--feedback',`var(--${live?'accent':stopped?'io':failed?'danger':'net'})`);
  if(live)$('#state').innerHTML='<i class="dot"></i>'+label+'中';
 }

 document.title='PlantUMES 发版控制台 · 操作日志交互原型';
 document.body.classList.add('checks-prototype');
 $('.log-comparison').hidden=true;
 $('.bottom .preview').textContent='Version 1.0.3 Designed By yangjun1';
 $('.bottom [data-act=reset]').hidden=true;
 $('#snapshot-label').hidden=true;
 $('#snapshot-note').textContent=$('.bottom .preview').textContent;
 const copy=document.createElement('button');
 copy.id='use-remote-version';
 copy.title='使用 MES 服务器版本作为目标版本';
 copy.setAttribute('aria-label',copy.title);
 copy.innerHTML=icon('Copy',16);
 copy.onclick=()=>{
  const field=$('#target');
  field.value=$('#remote').textContent;
  field.dispatchEvent(new Event('input'));
  field.focus();
  field.select();
 };
 $('#remote').after(copy);
 document.addEventListener('click',e=>{if(e.target.closest('#theme'))saveView()});
 return {seed,start,stop,detach,html,copyText,render:renderStatus,get active(){return !!current?.view.live}};
}
