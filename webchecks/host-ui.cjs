const {JSDOM} = require('jsdom'), fs=require('node:fs'), assert=require('node:assert');
const html=fs.readFileSync("src/SyncFlow/WebUiHtml.cs","utf8").split('"""')[1];
const state={lightless:'Lightless', running:false, adaptive:true,refreshSeconds:180,totalSelected:2,maxSelected:5,totalLanes:2,routingSession:"test",hosts:[]};
const calls=[];
const dom=new JSDOM(html,{runScripts:"dangerously",url:'http://localhost/',beforeParse(w){
  w.fetch=async (path,opt)=>{
    if(path==='/api/state')return {ok:true,json:async()=>state};
    const data=JSON.parse(opt.body);
    calls.push(data);
    if(path==='/api/routing')Object.assign(state,{adaptive:data.adaptive,refreshSeconds:data.seconds});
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
    await tick();$('#refreshSeconds').value='600';$('#refreshSeconds').onchange();await tick();assert(state.refreshSeconds===600);
    $('#toggleRunBtn').click();await tick();assert(!$('#hosts img')&&$('#hosts').textContent.includes("大阪"));
    for(let key of ['pin','stock','auto','reset']){
        $('#hosts button[data-action="'+key+'"]').click();await tick();assert(calls.at(-1).action===key);
    }
    console.log("PASS jsdom WebUI synthetic state, settings, display, escaping, pin, stock, auto, reset");
})().finally(()=>dom.window.close());
