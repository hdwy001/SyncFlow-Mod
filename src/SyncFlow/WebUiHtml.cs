using System.Text;

namespace SyncFlow;

internal static class WebUiHtml
{
    private static byte[] ReadIcon()
    {
        using var input = typeof(WebUiHtml).Assembly.GetManifestResourceStream("SyncFlow.icon.png")
            ?? throw new InvalidOperationException("Missing SyncFlow icon");
        using var result = new MemoryStream();
        input.CopyTo(result);
        return result.ToArray();
    }
    public static readonly byte[] IconBytes = ReadIcon();
    public static readonly byte[] PageBytes = Encoding.UTF8.GetBytes("""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<link rel="icon" type="image/png" href="/icon.png" />
<title>SyncFlow · 节点管理 WebUI</title>
<style>
:root{
  --bg:#0f0d15;--panel:#181523;--panel2:#201c2e;--border:#2f2844;
  --accent:#9d7cf8;--accent2:#7c56e8;--ok:#5ad896;--danger:#f26b6b;--warn:#f0b857;
  --text:#eeeaf8;--muted:#9890b0;
}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--text);font-family:"Segoe UI","Microsoft YaHei UI",system-ui,sans-serif;font-size:14px;line-height:1.5}
.wrap{max-width:1120px;margin:0 auto;padding:20px 18px 48px}
header{display:flex;flex-wrap:wrap;gap:12px;align-items:center;justify-content:space-between;background:var(--panel);border:1px solid var(--border);border-radius:14px;padding:16px 20px;margin-bottom:16px}
.brand{display:flex;align-items:center;gap:12px}.brand img{border-radius:12px}.brand h1{flex-wrap:wrap;margin:0;font-size:18px;letter-spacing:.3px;display:flex;align-items:center;gap:10px}
.badge{font-size:12px;padding:2px 9px;border-radius:999px;background:var(--panel2);border:1px solid var(--border);color:var(--muted)}
.badge.ok{color:var(--ok);border-color:rgba(90,216,150,.4);background:rgba(90,216,150,.1)}
.badge.warn{color:var(--warn);border-color:rgba(240,184,87,.4);background:rgba(240,184,87,.1)}
.sub{color:var(--muted);font-size:12px;margin-top:4px}
.actions{display:flex;flex-wrap:wrap;gap:10px;align-items:center}
button{border:1px solid var(--border);background:var(--panel2);color:var(--text);padding:7px 14px;border-radius:8px;cursor:pointer;font-size:13px;transition:.15s}
button:hover:not(:disabled){border-color:var(--accent);background:#28223a}
button:disabled{opacity:.45;cursor:not-allowed}
button.primary{background:var(--accent2);border-color:var(--accent);color:#fff;font-weight:600}
button.primary:hover:not(:disabled){background:var(--accent)}
button.danger{border-color:rgba(242,107,107,.45);color:var(--danger)}
button.danger:hover:not(:disabled){background:rgba(242,107,107,.15)}
button.sm{padding:4px 10px;font-size:12px}
label.toggle{display:inline-flex;align-items:center;gap:7px;cursor:pointer;user-select:none;background:var(--panel2);border:1px solid var(--border);padding:6px 12px;border-radius:8px}
input[type=checkbox]{accent-color:var(--accent);width:15px;height:15px;cursor:pointer}
input[type=text],input[type=password],textarea,select{
  background:#120f1c;border:1px solid var(--border);color:var(--text);border-radius:8px;padding:8px 11px;font-size:13px;outline:none
}
input:focus,textarea:focus,select:focus{border-color:var(--accent)}
textarea{width:100%;min-height:84px;resize:vertical;font-family:Consolas,monospace;font-size:12px}
.card{background:var(--panel);border:1px solid var(--border);border-radius:14px;padding:16px 18px;margin-bottom:16px}
.card h2{margin:0 0 12px;font-size:15px;display:flex;align-items:center;justify-content:space-between;gap:8px}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(310px,1fr));gap:14px}
.row{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:8px}
.row input{flex:1;min-width:140px}
.toast{padding:10px 14px;border-radius:10px;margin-bottom:14px;font-size:13px;display:none;border:1px solid var(--border);background:var(--panel2)}
.toast.show{display:block}
.toast.err{border-color:rgba(242,107,107,.5);background:rgba(242,107,107,.12);color:#ffc6c6}
.toast.ok{border-color:rgba(90,216,150,.5);background:rgba(90,216,150,.1);color:#c9f7de}
.toolbar{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:12px}
.toolbar input[type=text]{flex:1;min-width:200px}
.source-block{border:1px solid var(--border);border-radius:11px;background:#13101d;margin-bottom:12px;overflow:hidden}
.source-head{display:flex;flex-wrap:wrap;gap:8px;align-items:center;justify-content:space-between;padding:10px 14px;background:var(--panel2);border-bottom:1px solid var(--border)}
.source-title{font-weight:600;display:flex;align-items:center;gap:8px;flex-wrap:wrap}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:8px 10px;text-align:left;border-bottom:1px solid rgba(47,40,68,.6)}
th{color:var(--muted);font-weight:500;font-size:12px;background:rgba(255,255,255,.015)}
tr:last-child td{border-bottom:none}
tr.selected{background:rgba(157,124,248,.11)}
tr.disabled td{opacity:.5}
.pill{display:inline-block;padding:1px 7px;border-radius:6px;font-size:11px;background:#26203a;color:#cbb9ff}
.muted{color:var(--muted);font-size:12px}
.empty{padding:20px;text-align:center;color:var(--muted)}
</style>
</head>
<body>
<div class="wrap">
  <header>
    <div class="brand">
      <img src="/icon.png" width="48" height="48" alt="" />
      <div><h1>SyncFlow 节点管理 <span id="runBadge" class="badge">加载中…</span></h1>
      <div class="sub" id="llStatus">正在连接游戏内插件…</div></div>
    </div>
    <div class="actions">
      <label class="toggle"><input type="checkbox" id="directChk" /> 加入直连</label>
      <span class="badge" id="laneBadge">0 / 5 代理</span>
      <button id="toggleRunBtn" class="primary">开启分流</button>
    </div>
  </header>

  <div id="toast" class="toast"></div>
  <div class="card">
    <h2>节点测速与自动择优 <span class="badge" id="trialProgress"></span></h2>
    <div class="actions">
      <select id="trialScope" aria-label="测速范围"><option value="chosen">已勾选节点</option><option value="all">全部可用节点</option></select>
      <label>最多选用 <select id="trialLimit"><option>1</option><option>2</option><option selected>3</option><option>4</option><option>5</option></select></label>
      <button id="trialOnly">测速并自动勾选</button>
      <button id="trialStart" class="primary">测速择优并开启下载</button>
      <button id="trialCancel" class="danger" hidden>取消测速</button>
    </div>
    <p class="muted" id="trialHint"></p>
    <div id="trialInfo"></div>
    <div style="max-height:280px;overflow:auto" id="trialReport"></div>
  </div>
  <div class="card">
    <h2>月海登录加速 <span class="badge" id="loginBadge"></span></h2>
    <div class="actions"><button id="loginStart">测试主站并自动择优登录</button>
      <span id="loginInfo"></span></div>
    <p class="muted">仅使用当前勾选的可信节点。月海设为 Automatic。比较三轮主站延迟，保持已有连接。</p>
    <div style="overflow:auto" id="loginReport"></div>
  </div>

  <div class="card">
    <h2>下载选路 <span class="muted" id="hostCount"></span></h2>
    <div class="actions">
      <label class="toggle"><input type="checkbox" id="adaptive" /> 按下载主机自动选路</label>
      <label>重新采样间隔 <select id="refreshSeconds">
        <option value="60">1 分钟</option><option value="180">3 分钟</option><option value="600">10 分钟</option>
      </select></label>
    </div>
    <p class="muted" id="routeHint"></p>
    <div id="hosts"></div>
  </div>

  <div id="statsCard" class="card" style="display:none">
    <h2>实时分流统计 <span class="muted" id="statsMeta"></span></h2>
    <table>
      <thead><tr><th>线路</th><th>传输中</th><th>已读完</th><th>失败</th><th>已读 MiB</th><th>最近耗时(s)</th></tr></thead>
      <tbody id="statsBody"></tbody>
    </table>
  </div>

  <div class="card">
    <h2>新增 / 导入节点 <span class="muted">默认仅本次使用</span></h2>
    <label class="toggle"><input id="rememberImport" type="checkbox" /> 在本机明文保存本次导入的订阅链接和节点凭据</label>
    <div class="grid">
      <div>
        <div class="muted" style="margin-bottom:6px">1) 导入 HTTPS 订阅链接（Clash / Mihomo / Base64 / URI）</div>
        <div class="row"><input id="subName" type="text" placeholder="备注名称（可选，默认取域名）" /></div>
        <div class="row">
          <input id="subUrl" type="password" placeholder="https:// 订阅链接" />
          <button class="primary" id="importUrlBtn">导入订阅</button>
        </div>
      </div>
      <div>
        <div class="muted" style="margin-bottom:6px">2) 手填 HTTP / SOCKS5 代理节点</div>
        <div class="row"><input id="mAddr" type="text" placeholder="http://127.0.0.1:7890 或 socks5://host:port" /></div>
        <div class="row">
          <input id="mUser" type="text" placeholder="用户名（可选）" />
          <input id="mPass" type="password" placeholder="密码（可选）" />
          <button class="primary" id="addManualBtn">添加节点</button>
        </div>
      </div>
    </div>
    <div style="margin-top:10px">
      <div class="muted" style="margin-bottom:6px">3) 粘贴导入节点（支持单条/多条 vless:// vmess:// trojan:// ss:// hy2:// 或 Base64 / Clash YAML）</div>
      <div class="row">
        <input id="rawName" type="text" placeholder="分组名称（可选）" style="max-width:260px" />
        <button class="primary" id="importRawBtn">解析粘贴内容</button>
      </div>
      <textarea id="rawText" placeholder="在此粘贴节点 URI（每行一条）或 Clash YAML / Base64 文本…"></textarea>
    </div>
  </div>

  <div class="card">
    <h2>
      <span>导入节点 <span class="badge" id="importedCount">0</span></span>
      <button class="sm" id="clearSelBtn">清空全部勾选</button>
    </h2>
    <div class="toolbar">
      <input id="searchBox" type="text" placeholder="搜索节点名称、地区、协议或分组…" />
      <label class="toggle"><input type="checkbox" id="onlySelChk" /> 只看已选</label>
    </div>
    <div id="sourcesWrap"></div>
  </div>

  <div class="card">
    <h2>手填 HTTP / SOCKS5 代理 <span class="badge" id="manualCount">0</span></h2>
    <div id="manualWrap"></div>
  </div>
</div>

<script>
let state = null;
const $ = id => document.getElementById(id);

function showToast(msg, type='') {
  const el = $('toast');
  if (!msg) { el.className = 'toast'; return; }
  el.textContent = msg;
  el.className = 'toast show ' + type;
}

async function api(path, body) {
  const opt = body === undefined
    ? { method: 'GET' }
    : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) };
  const res = await fetch(path, opt);
  const data = await res.json();
  if (data.state) { state = data.state; render(); }
  else if (path === '/api/state') { state = data; render(); }
  if (!res.ok || data.ok === false) {
    showToast(data.error || '操作失败', 'err');
    return false;
  }
  return true;
}

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}

function updateRouting() {
  api('/api/routing', {adaptive:$('adaptive').checked,seconds:Number($('refreshSeconds').value)});
}
$('adaptive').onchange = $('refreshSeconds').onchange = updateRouting;
$('hosts').onclick = event => {
  const button = event.target.closest('button[data-action]');
  if (!button) return;
  const {host,action,index} = button.dataset;
  api('/api/host', {session:state.routingSession,host,action,index:Number(index ?? -1)});
};
function renderRouting() {
  $('adaptive').checked = state.adaptive;
  $('adaptive').disabled = state.running;
  $('refreshSeconds').value = String(state.refreshSeconds);
  $('refreshSeconds').disabled = state.running || !state.adaptive;
  const hosts = state.hosts || [];
  $('hostCount').textContent = state.running ? ('本轮已记录 ' + hosts.length + ' 个主机') : '';
  $('routeHint').textContent = (state.adaptive ? '只用正常下载采样。到期后等新文件，不额外发请求。' : '均衡模式优先分给空闲线路。') +
    (state.running ? ' 仅影响后续文件。固定线路只在本轮生效，重新学习保留固定设置。' : ' 选好线路后手动开启分流。');
  const html = hosts.map(h => {
    const label = id => id >= 0 ? (id+1)+' · '+esc(h.Lanes[id].Name) : id === -2 ? '原版' : '等待采样';
    const btn = (action,text,idx,active) => `<button data-host="${esc(h.Host)}" data-action="${action}" data-index="${idx}" ${active?'disabled':''}>${text}</button>`;
    return `<h3>${esc(h.Host)}</h3>
      <p>最近 ${label(h.Last)}（${esc(h.Reason)}） · 预计最快 ${label(h.Best)}</p>
      <div class="actions">${btn('auto',h.Policy===-1?'已跟随全局':'跟随全局',-1,h.Policy===-1)}
      ${btn('stock',h.Policy===-2?'已用原版':'走原版',-2,h.Policy===-2)} ${btn('reset','重新学习',-1,false)}</div>
      <table><thead><tr><th>线路</th><th>进行中</th><th>样本</th><th>响应 ms</th><th>MiB/s</th><th>操作</th></tr></thead>
      <tbody>${h.Lanes.map(l=>`<tr><td>${label(l.Index)}</td><td>${l.Active}</td><td>${l.Samples}</td>
        <td>${l.Samples?l.HeaderMs:'—'}</td><td>${l.MiBps||'—'}</td>
        <td>${btn('pin',h.Policy===l.Index?'已固定':'固定',l.Index,h.Policy===l.Index)}</td></tr>`).join('')}</tbody></table>`;
  }).join('');
  if ($('hosts').innerHTML !== html) $('hosts').innerHTML = html;
}

function showTrials() {
  const test = state.trial || {}, login = state.loginState || {};
  const total = (state.sources || []).reduce((n,g)=> n+g.nodes.filter(x=>!x.reason).length,0) + (state.manualNodes || []).length;
  const all = $('trialScope').value === 'all';
  const n = all ? total : state.totalSelected;
  $('trialProgress').textContent = test.running ? test.done+' / '+test.count : '两轮测速';
  $('trialHint').textContent = 'Cloudflare 测速，最多 '+n+' MiB 响应体。跳过标明 5 倍及以上的节点。成功后替换勾选，并开启按主机选路。';
  $('trialCancel').hidden = !test.running;
  for (const key of ['trialOnly','trialStart','trialScope','trialLimit'])
      $(key).disabled = !!(state.testing || state.running || state.importing || login.pending);
  $('trialInfo').textContent = test.info || '';
  $('trialReport').innerHTML = !test.rows?.length ? '' :
    '<table><thead><tr><th>节点</th><th>成功</th><th>首包</th><th>含握手速度</th><th>结果</th></tr></thead><tbody>'+
    test.rows.map(r=>`<tr class="${r.Picked?'selected':''}"><td>${esc(r.Name)}</td><td>${r.Passed}/2</td><td>${r.Passed===2?r.HeaderMs+' ms':'—'}</td><td>${r.Passed===2?r.Speed.toFixed(2)+' MiB/s':'—'}</td><td>${r.Picked?'优选':esc(r.Status)}</td></tr>`).join('')+'</tbody></table>';
  $('loginBadge').textContent = login.pending ? '检测中' : login.inUse ? '主站加速中' : login.active ? '等待月海选路' : '原线路';
  $('loginInfo').textContent = login.info || '';
  $('loginStart').textContent = login.active ? '停止登录加速' : '测试主站并自动择优登录';
  $('loginStart').disabled = !login.active && !!(state.testing || state.importing);
  $('loginReport').innerHTML = !login.rows?.length ? '' :
    '<table><thead><tr><th>主站线路</th><th>成功</th><th>中位延迟</th><th>波动</th></tr></thead><tbody>'+
    login.rows.map(r=>`<tr class="${r.Chosen?'selected':''}"><td>${r.Chosen?'选用 · ':''}${esc(r.Name)}</td><td>${r.Success}/3</td><td>${r.Success===3?r.MedianMs+' ms':'—'}</td><td>${r.Success===3?r.SpreadMs+' ms':'—'}</td></tr>`).join('')+'</tbody></table>';
}
function trialRun(start) {
  const all = $('trialScope').value === 'all';
  if (all && !confirm('将测速所有可用节点（含未勾选），并按结果替换勾选。请确认节点可信且可消耗流量。')) return;
  api('/api/trial/start',{all,limit:Number($('trialLimit').value),start});
}
$('trialScope').onchange = showTrials;
$('trialOnly').onclick = ()=>trialRun(false);
$('trialStart').onclick = ()=>trialRun(true);
$('trialCancel').onclick = ()=>api('/api/trial/cancel',{});
$('loginStart').onclick = ()=>api(state.loginState?.active?'/api/login/stop':'/api/login/start',{});
function render() {
  if (!state) return;
  renderRouting();
  showTrials();
  $('llStatus').textContent = state.lightless + (state.importing ? '  ·  正在解析导入…' : '');
  const rb = $('runBadge');
  rb.textContent = state.running ? '分流运行中' : (state.importing ? '导入中…' : '已关闭');
  rb.className = 'badge ' + (state.running ? 'ok' : (state.importing ? 'warn' : ''));

  $('directChk').checked = !!state.addDirect;
  $('directChk').disabled = state.running;
  $('laneBadge').textContent = `${state.totalSelected} / ${state.maxSelected} 代理 · 共 ${state.totalLanes} 条线路`;

  const btn = $('toggleRunBtn');
  btn.textContent = state.running ? '停止并恢复原版' : '开启分流';
  btn.className = state.running ? 'danger' : 'primary';
  btn.disabled = state.importing || state.testing;

  if (state.message) showToast(state.message, state.running ? 'ok' : 'err');
  else if (state.hint) showToast(state.hint, 'ok');

  // Stats
  if (state.stats) {
    $('statsCard').style.display = 'block';
    $('statsMeta').textContent = `本轮直链请求 ${state.stats.eligible} · 峰值并发 ${state.stats.peak} 条线路 · 原路径 ${state.stats.bypassed}`;
    $('statsBody').innerHTML = state.stats.lanes.map(l => `
      <tr>
        <td>${esc(l.name)}</td><td>${l.active}</td><td>${l.completed}</td><td>${l.failures}</td><td>${l.mib.toFixed(2)}</td><td>${l.lastSec.toFixed(2)}</td>
      </tr>`).join('');
  } else {
    $('statsCard').style.display = 'none';
  }

  // Imported sources
  const q = $('searchBox').value.trim().toLowerCase();
  const onlySel = $('onlySelChk').checked;
  let totalVisible = 0;
  const srcHtml = (state.sources || []).map(src => {
    const filtered = src.nodes.filter(n => {
      if (onlySel && !n.selected) return false;
      if (!q) return true;
      return n.name.toLowerCase().includes(q) || n.kind.toLowerCase().includes(q) || src.name.toLowerCase().includes(q);
    });
    totalVisible += filtered.length;
    const rows = filtered.length === 0
      ? `<tr><td colspan="5" class="empty">当前筛选条件下无节点</td></tr>`
      : filtered.map(n => `
        <tr class="${n.selected ? 'selected' : ''} ${n.reason ? 'disabled' : ''}">
          <td style="width:48px">
            <input type="checkbox" ${n.selected ? 'checked' : ''} ${n.reason || state.running ? 'disabled' : ''}
              onchange="toggleNode('${esc(src.key)}', ${n.id}, this.checked)" />
          </td>
          <td>${esc(n.name)}</td>
          <td style="width:110px"><span class="pill">${esc(n.kind)}</span></td>
          <td style="width:140px" class="muted">${n.reason ? esc(n.reason) : (n.selected ? '已选择' : '可用')}</td>
          <td style="width:70px">
            <button class="sm danger" ${state.running ? 'disabled' : ''} onclick="delNode('${esc(src.key)}', ${n.id})">删除</button>
          </td>
        </tr>`).join('');

    return `
      <div class="source-block">
        <div class="source-head">
          <div class="source-title">
            <span>${esc(src.name)}</span> <span class="badge">${src.remember ? '本机保存' : '仅本次'}</span>
            <span class="pill">${esc(src.format)}</span>
            <span class="muted">显示 ${filtered.length} / ${src.nodes.length} · 更新 ${esc(src.updatedAt)}</span>
          </div>
          <div class="actions">
            ${src.hasUrl ? `<button class="sm" ${state.running || state.importing ? 'disabled' : ''} onclick="refreshSrc('${esc(src.key)}')">刷新订阅</button>` : ''}
            ${src.hiddenCount > 0 ? `<button class="sm" ${state.running ? 'disabled' : ''} onclick="restoreSrc('${esc(src.key)}')">恢复已删(${src.hiddenCount})</button>` : ''}
            <button class="sm danger" ${state.running ? 'disabled' : ''} onclick="delSrc('${esc(src.key)}')">删除分组</button>
          </div>
        </div>
        <table>
          <thead><tr><th>选择</th><th>节点名称</th><th>协议</th><th>状态</th><th>操作</th></tr></thead>
          <tbody>${rows}</tbody>
        </table>
      </div>`;
  }).join('');

  $('importedCount').textContent = totalVisible;
  $('sourcesWrap').innerHTML = (state.sources || []).length === 0
    ? '<div class="empty">还没有导入节点，可在上方导入订阅或粘贴节点链接。</div>'
    : srcHtml;

  // Manual nodes
  const manuals = state.manualNodes || [];
  $('manualCount').textContent = manuals.length;
  $('manualWrap').innerHTML = manuals.length === 0
    ? '<div class="empty">暂无手填 HTTP / SOCKS5 代理节点。</div>'
    : `<table>
        <thead><tr><th style="width:48px">选择</th><th>代理地址</th><th>认证</th><th style="width:80px">操作</th></tr></thead>
        <tbody>${manuals.map(m => `
          <tr class="${m.selected ? 'selected' : ''}">
            <td><input type="checkbox" ${m.selected ? 'checked' : ''} ${state.running ? 'disabled' : ''} onchange="toggleManual('${esc(m.address)}', this.checked)" /></td>
            <td>${esc(m.label)}</td>
            <td class="muted">${m.hasUser ? '已填用户名' + (m.hasPassword ? ' · 已填密码' : '') : '无'}</td>
            <td><button class="sm danger" ${state.running ? 'disabled' : ''} onclick="delManual('${esc(m.address)}')">删除</button></td>
          </tr>`).join('')}
        </tbody>
      </table>`;
}

window.toggleNode = (sourceKey, id, selected) => api('/api/nodes/select', { sourceKey, id, selected });
window.delNode = (sourceKey, id) => api('/api/nodes/delete', { sourceKey, id });
window.refreshSrc = (key) => api('/api/sources/refresh', { key }).then(ok => { if (ok) showToast('正在后台刷新订阅…', 'ok'); });
window.restoreSrc = (key) => api('/api/sources/restore', { key });
window.delSrc = (key) => { if (confirm('确定删除整个节点分组吗？')) api('/api/sources/delete', { key }); };
window.toggleManual = (address, selected) => api('/api/manual/select', { address, selected });
window.delManual = (address) => api('/api/manual/delete', { address });

$('directChk').onchange = e => api('/api/direct', { enabled: e.target.checked });
$('toggleRunBtn').onclick = () => api(state && state.running ? '/api/downloads/stop' : '/api/downloads/start', {});
$('clearSelBtn').onclick = () => api('/api/nodes/clear-selection', {});
$('importUrlBtn').onclick = async () => {
  const url = $('subUrl').value.trim(), name = $('subName').value.trim();
  if (await api('/api/sources/import-url', { url, name, remember: $('rememberImport').checked })) {
    $('rememberImport').checked = false; $('subUrl').value = ''; $('subName').value = '';
    showToast('已开始下载并解析订阅…', 'ok');
  }
};
$('importRawBtn').onclick = async () => {
  const text = $('rawText').value, name = $('rawName').value.trim();
  if (await api('/api/sources/import-raw', { text, name, remember: $('rememberImport').checked })) {
    $('rememberImport').checked = false; $('rawText').value = ''; $('rawName').value = '';
    showToast('正在解析粘贴的节点…', 'ok');
  }
};
$('addManualBtn').onclick = async () => {
  const address = $('mAddr').value.trim(), user = $('mUser').value, password = $('mPass').value;
  if (await api('/api/manual/add', { address, user, password })) {
    $('mAddr').value = ''; $('mUser').value = ''; $('mPass').value = '';
    showToast('已添加并保存手填节点。', 'ok');
  }
};
$('searchBox').oninput = render;
$('onlySelChk').onchange = render;

api('/api/state');
setInterval(() => {
  if (!document.hidden && state && (state.running || state.importing || state.testing || state.loginState?.active)) api('/api/state');
}, 1500);
</script>
</body>
</html>
""");
}
