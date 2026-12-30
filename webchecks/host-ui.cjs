const {JSDOM} = require('jsdom'), fs=require('node:fs'), assert=require('node:assert');
const html=fs.readFileSync("src/SyncFlow/WebUiHtml.cs","utf8").split('"""')[1];
const state={lightless:'Lightless', running:false, adaptive:true,refreshSeconds:180,totalSelected:2,maxSelected:5,totalLanes:2,routingSession:"test",hosts:[]};
const calls=[], paths=[];
const dom=new JSDOM(html,{runScripts:"dangerously",url:'http://localhost/',beforeParse(w){
  w.fetch=async (path,opt)=>{
    if(path==='/api/state')return {ok:true,json:async()=>state};
    const data=JSON.parse(opt.body);
    calls.push(data); paths.push(path);
    if(path==='/api/trial/start'||path==='/api/trial/moon')Object.assign(state,{testing:true,trial:{running:true,done:1,count:2}});
    if(path==='/api/trial/cancel')Object.assign(state,{testing:false,trial:{running:false,info:'已取消'}});
    if(path==='/api/login/start')Object.assign(state,{loginState:{active:true,rows:[{Name:'主站 <img src=no>',Chosen:true,Success:3,MedianMs:47,SpreadMs:20}]}});
    if(path==='/api/login/stop')Object.assign(state,{loginState:{active:false}});
    if(path==='/api/downloads/start')Object.assign(state,{running:true,hosts:[{Host:"cdn.syncflow.test",Last:0,Best:1,Reason:'test',Policy:-1,Lanes:["测试 <img src=no>","大阪"].map((Name,Index)=>({Index,Name,Active:1,Samples:4,HeaderMs:50,MiBps:12.4}))}]});
    if(path==='/api/host'){
      assert(data.session==="test"&&data.host==="cdn.syncflow.test");
      if(data.action!=="reset")state.hosts[0].Policy=data.index;
    }
    return {ok:true,json:async()=>({ok:true,state})};
  };
}});
const $=q=>dom.window.document.querySelector(q),tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
    await tick();
    $('#trialOnly').click();await tick();
    assert.deepStrictEqual(calls.at(-1),{all:false,limit:3,start:false});
    assert($('#trialStart').disabled && !$('#trialCancel').hidden && $('#trialProgress').textContent==='1 / 2');
    $('#trialCancel').click();await tick();assert($('#trialInfo').textContent==='已取消');
    $('#trialScope').value='all';$('#trialLimit').value='1';
    dom.window.confirm=()=>false;$('#trialStart').click();await tick();assert(paths.at(-1)==='/api/trial/cancel');
    dom.window.confirm=()=>true;$('#trialStart').click();await tick();
    assert.deepStrictEqual(calls.at(-1),{all:true,limit:1,start:true});
    $('#trialCancel').click();await tick();
    assert(!$('#refreshSeconds')&&!$('#adaptive'));
    $('#trialMoon').click();await tick();
    assert(paths.at(-1)==='/api/trial/moon' && calls.at(-1).all===true && $('#trialMoon').disabled);
    $('#trialCancel').click();await tick();
    state.trial.rows=[{Host:'alpha.example <img src=no>',Name:'test <img src=no>',Picked:true,Passed:2,HeaderMs:15,Speed:3.151}];
    $('#loginStart').click();await tick();
    assert(paths.at(-1)==='/api/login/start' && !$('#loginReport img') && $('#loginReport').textContent.includes('47 ms'));
    assert($('#trialReport').textContent.includes('alpha.example') && !$('#trialReport img') && $('#trialReport').textContent.includes('3.15 MiB/s'));
    $('#loginStart').click();await tick();assert(paths.at(-1)==='/api/login/stop');
    console.log('PASS jsdom node trial defaults, scope, confirmation, cancel, progress, results, login toggle and escaped labels');
    $('#toggleRunBtn').click();await tick();assert(!$('#hosts img')&&$('#hosts').textContent.includes("大阪"));
    for(let key of ['pin','stock','auto']){
        $('#hosts button[data-action="'+key+'"]').click();await tick();assert(calls.at(-1).action===key);
    }
    console.log("PASS jsdom WebUI synthetic state, settings, display, escaping, pin, stock, auto, Moon server trial");
})().finally(()=>dom.window.close());
