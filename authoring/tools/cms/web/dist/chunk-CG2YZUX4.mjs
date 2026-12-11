var ht=`/* Scoped under the plugins' root (host/mount.ts), so nothing here reaches Studio's own page. */
.wandering-cms {
& {
  color-scheme: dark;
  --bg: #151918;
  --panel: #202622;
  --raised: #252e27;
  --line: #39443c;
  --text: #f2eee5;
  --muted: #b1bdb2;
  --accent: #e4b282;
  --accent-ink: #271c13;
  --green: #9ed2ad;
  font: 16px/1.5 system-ui, sans-serif;
  background: var(--bg);
  color: var(--text);
}
& *, & { box-sizing: border-box; }
a { color: var(--accent); text-underline-offset: .16em; }
:focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
h1, h2, h3, p { margin: 0; }
h1, h2 { font-family: Georgia, serif; font-weight: 500; }
h1 { font-size: clamp(2.3rem, 4vw, 3.7rem); line-height: 1.1; letter-spacing: -.035em; }
h2 { font-size: 1.5rem; }
h3 { font-size: 1.05rem; }
.muted, dt, small, caption { color: var(--muted); }
code { color: var(--accent); font-size: .85em; }
small { font-size: .83rem; }
.visually-hidden { clip-path: inset(50%); position: absolute; width: 1px; height: 1px; overflow: hidden; white-space: nowrap; }
.shell { max-width: 2100px; margin: auto; min-height: 100%; }
.navigation { display: flex; flex-wrap: wrap; gap: 4px; padding: 8px clamp(18px, 3.4vw, 64px) 0; border-bottom: 1px solid var(--line); background: #1a211c; }
.navigation a, .external { color: var(--muted); text-decoration: none; padding: 7px 12px; border-radius: 5px 5px 0 0; }
.navigation a:hover, .navigation a[aria-current] { background: var(--raised); color: var(--text); }
.navigation a[aria-current] { box-shadow: inset 0 -3px var(--accent); }
.external { display: block; margin-top: 25px; border: 1px solid var(--line); color: var(--accent); }
.workspace { padding: 0 clamp(18px, 3.4vw, 64px) 60px; min-width: 0; }
.actions, .filters { display: flex; align-items: end; flex-wrap: wrap; gap: 8px; }

input, select, button, .button { font: inherit; color: var(--text); background: var(--panel); border: 1px solid var(--line); border-radius: 5px; min-height: 36px; padding: 6px 11px; }
select { appearance: none; padding-right: 34px; background-image: linear-gradient(45deg, transparent 50%, var(--muted) 50%), linear-gradient(135deg, var(--muted) 50%, transparent 50%); background-position: calc(100% - 15px) 54%, calc(100% - 10px) 54%; background-size: 5px 5px; background-repeat: no-repeat; }
button, .button { cursor: pointer; text-decoration: none; display: inline-flex; align-items: center; width: fit-content; white-space: nowrap; }
button:hover, .button:hover, .external:hover { border-color: var(--accent); }
button:disabled { opacity: .62; cursor: wait; }
.primary { background: var(--accent); color: var(--accent-ink); border-color: var(--accent); font-weight: 650; }
.page-heading, .section-heading, .output { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; }
.page-heading { margin: 28px 0 22px; }
.page-heading p, .output p, .brief { color: var(--muted); margin-top: 6px; }
.breadcrumb { display: inline-block; margin-top: 24px; font-size: .89rem; }
.breadcrumb + .page-heading { margin-top: 13px; }
.brief { max-width: 800px; margin: -6px 0 22px; }
.panel { background: var(--panel); border: 1px solid var(--line); border-radius: 7px; }
.panel { padding: 16px; margin-bottom: 14px; }
.panel h2 { margin-bottom: 6px; }
.table-wrap { overflow-x: auto; }
table { width: 100%; border-collapse: collapse; font-size: .88rem; text-align: left; }
th { color: var(--muted); font-weight: 550; }
th, td { padding: 9px 9px; border-bottom: 1px solid var(--line); vertical-align: top; }
tbody tr:last-child td { border-bottom: 0; }
td:first-child code { display: block; }
.chip { display: inline-block; color: var(--muted); background: #2b332c; padding: 2px 7px; border-radius: 4px; font-size: .77rem; white-space: nowrap; }
.chip.approved { color: #d1f0d7; background: #224533; }
.chip.needs-Patch, .chip.needs-check { color: #f6d9a2; background: #493a24; }
.chip.failed, .chip.rejected { color: #ffb5ac; background: #4a2925; }
.filters { margin: 0 0 16px; }
.filters output { color: var(--muted); padding: 5px 4px; }

.preview { height: 126px; display: grid; place-items: center; overflow: hidden; min-width: 0; background: #303a31; border-radius: 5px; }
.preview img { display: block; width: 100%; height: 100%; min-height: 0; object-fit: contain; padding: 5px; }
.preview.pixel img { image-rendering: pixelated; }
.output { margin: 10px 0 2px; font-size: .9rem; }
.output p { margin: 3px 0 0; font-size: .86rem; }
.facts { display: flex; flex-wrap: wrap; gap: 12px 25px; }
.facts dt { font-size: .82rem; }
.facts dd { margin: 1px 0 0; font-size: .94rem; }
figcaption { font-size: .82rem; margin-top: 6px; color: var(--muted); }
figcaption button { font-size: .8rem; min-height: 28px; margin-top: 4px; }
.source-link { display: inline-block; margin: 2px 0 5px; font-size: .88rem; }
.asset-views { grid-template-columns: repeat(2, minmax(0, 1fr)); }
.asset-views .preview { height: auto; aspect-ratio: 16 / 9; }
.empty { color: var(--muted); padding: 13px 0; }
#action-status { margin: 8px 0; color: var(--accent); }
#action-status:empty { display: none; }
summary { cursor: pointer; color: var(--accent); }
pre { overflow: auto; max-height: 340px; padding: 10px; background: var(--bg); }
pre.report { max-height: none; white-space: pre-wrap; font-size: .82rem; }
@media (max-width: 800px) {
  .shell { grid-template-columns: 1fr; }
  .sidebar { position: static; min-height: 0; padding: 12px 18px; border-right: 0; border-bottom: 1px solid var(--line); }
  .brand { padding-bottom: 8px; }
  .navigation { display: flex; flex-wrap: wrap; }
  .external { margin-top: 8px; width: fit-content; }
}
@media (max-width: 470px) {
}

  display: flex; flex-wrap: wrap; align-items: center; gap: 7px;
}
.filters .mark-filter { display: flex; align-items: center; align-self: center; gap: 6px; padding: 20px 2px 4px; }
button[data-mark][aria-pressed="true"] { color: var(--accent); border-color: var(--accent); background: #392e23; }
.review-good { color: #d1f0d7; background: #224533; }
.review-maybe { color: #f6d9a2; background: #493a24; }
.review-bad { color: #ffb5ac; background: #4a2925; }
.rating-bar button[aria-pressed="true"] { border-color: currentColor; }
.record-review .rating-bar { margin-bottom: 10px; }
.record-review label { display: block; margin-bottom: 6px; color: var(--muted); font-size: .89rem; }
.record-review textarea { display: block; width: 100%; margin-top: 3px; padding: 7px; font: inherit; color: var(--text); background: var(--bg); border: 1px solid var(--line); border-radius: 4px; }
.record-review output, .mark-bar output { color: var(--accent); padding-left: 5px; }
.record-review details { margin-top: 8px; }

/* Wandering additions */
.shell.wide { max-width: none; }
.warning { color: #f6d9a2; background: #3a3020; border: 1px solid #5c4a2a; border-radius: 5px; padding: 6px 10px; margin: 8px 0; }
.plain { list-style: none; padding: 0; margin: 6px 0; display: grid; gap: 4px; }
pre.json { max-height: 480px; font-size: .8rem; }
.golden-status { display: flex; flex-wrap: wrap; align-items: baseline; gap: 4px 14px; padding: 6px clamp(18px, 3.4vw, 64px); font-size: .86rem; color: var(--muted); border-bottom: 1px solid var(--line); }
.golden-status.stale strong { color: #f6d9a2; }
.golden-status .warning { margin: 0; }
.git-status { font-size: .82rem; color: var(--muted); }
&.inspector-slot .inspector { display: grid; gap: 6px; font-size: .9rem; min-width: 0; overflow-wrap: anywhere; }
&.inspector-slot .inspector pre.json { max-height: 320px; overflow: auto; }
.git-status li { overflow-wrap: anywhere; }
.atlas-heading { margin: 18px 0 12px; }
.atlas-heading h1 { font-size: 2rem; }
.atlas-body { display: grid; grid-template-columns: 270px minmax(0, 1fr); gap: 14px; align-items: start; }
.atlas-controls { display: grid; gap: 8px; position: sticky; top: 8px; max-height: calc(100vh - 16px); overflow: auto; }
.atlas-controls label { display: grid; gap: 3px; color: var(--muted); font-size: .86rem; }
.atlas-controls h3 { margin-top: 8px; font-family: Georgia, serif; font-weight: 500; }
.atlas-controls .toggle { display: flex; align-items: center; gap: 7px; color: var(--text); }
.toggle input { min-height: 0; accent-color: var(--accent); }
.toggle i, .legend i { display: inline-block; width: 12px; height: 12px; border-radius: 2px; border: 1px solid #0006; }
.legend { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: 1fr 1fr; gap: 3px 8px; font-size: .78rem; color: var(--muted); }
.legend li { display: flex; align-items: center; gap: 5px; }
.legend-ramp { display: grid; grid-template-columns: 1fr 1fr; font-size: .78rem; color: var(--muted); }
.legend-ramp i { grid-column: 1 / -1; height: 12px; border-radius: 3px; }
.legend-ramp span:last-child { text-align: right; }
.atlas-main { min-width: 0; }
.atlas-canvas { height: calc(100vh - 230px); min-height: 420px; border: 1px solid var(--line); border-radius: 7px; overflow: hidden; }
.atlas-canvas canvas { width: 100%; height: 100%; display: block; cursor: crosshair; touch-action: none; }
.atlas-readout { display: flex; flex-wrap: wrap; gap: 6px 16px; padding: 6px 2px; font-size: .84rem; min-height: 2em; }
.atlas-inspector { margin-top: 8px; }
.atlas-inspector .facts dd { overflow-wrap: anywhere; }
@media (max-width: 1000px) { .atlas-body { grid-template-columns: 1fr; } .atlas-controls { position: static; max-height: none; } }
.findings { margin: 4px 0 12px; padding-left: 20px; }
.findings li { margin: 3px 0; }
.findings li.bad { color: #ffb5ac; }
.cave-views { display: flex; flex-wrap: wrap; gap: 14px; align-items: flex-start; }
.cave-views figure { margin: 0; }
.cave-canvas { display: block; border: 1px solid var(--line); border-radius: 4px; image-rendering: pixelated; max-width: 100%; }
.cave-legend { grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); margin: 8px 0 12px; }
.route-profile { width: 100%; max-width: 900px; height: auto; background: #1a211c; border-radius: 6px; }
.warning-text { color: #f6d9a2; display: block; }
.cave-3d-controls { display: flex; flex-wrap: wrap; gap: 6px 16px; align-items: center; margin-bottom: 8px; }
.cave-3d-controls label { display: inline-flex; gap: 6px; align-items: center; color: var(--muted); font-size: .86rem; }
.cave-3d-controls input[type="range"] { min-height: 0; width: 140px; accent-color: var(--accent); }
.relief .atlas-controls > * { min-width: 0; }
.relief .atlas-controls select { width: 100%; }
.relief .atlas-controls small { overflow-wrap: anywhere; }
.relief-canvas { position: relative; height: calc(100vh - 150px); min-height: 480px; border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.relief-labels { position: absolute; inset: 0; pointer-events: none; overflow: hidden; }
.relief-label { position: absolute; left: 0; top: 0; padding: 0 4px; border-radius: 3px; background: #101412b0; color: #fff3d6; font: 600 .78rem/1.4 system-ui, sans-serif; white-space: nowrap; }
.relief-main { display: grid; gap: 8px; min-width: 0; }
.relief-readout { display: flex; flex-wrap: wrap; gap: 4px 18px; align-items: baseline; font-size: .9rem; }
.relief-readout code { font-size: .95rem; }
.relief-goto { display: flex; gap: 6px; }
.relief-goto input { width: 9.5em; }
.cave-3d-canvas { height: min(70vh, 620px); border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.influence-rules > div { display: grid; gap: 4px; }
.influence-rule { display: flex; justify-content: space-between; gap: 8px; text-align: left; min-height: 30px; padding: 4px 9px; }
.influence-rule small { color: inherit; opacity: .75; white-space: nowrap; }
.influence-map { border: 1px solid var(--line); border-radius: 7px; overflow: hidden; max-width: min(100%, calc(100vh - 230px)); aspect-ratio: 1; }
.influence-map canvas { width: 100%; height: 100%; display: block; cursor: crosshair; touch-action: none; }
.swatch { display: inline-block; width: 12px; height: 12px; border-radius: 2px; border: 1px solid #0006; vertical-align: -1px; }
.town-blocks { display: grid; grid-template-columns: 220px minmax(0, 1fr); gap: 14px; align-items: start; }
.town-block-list { display: grid; gap: 10px; position: sticky; top: 8px; max-height: calc(100vh - 16px); overflow: auto; }
.town-block-list h3 { margin: 0 0 4px; font-family: Georgia, serif; font-weight: 500; text-transform: capitalize; }
.town-block-list a { display: flex; gap: 8px; align-items: center; padding: 4px; border: 1px solid transparent; border-radius: 5px; color: var(--text); text-decoration: none; }
.town-block-list a[aria-current="page"] { border-color: var(--accent); background: var(--panel); }
.town-block-list small { display: block; }
.town-block-main { display: grid; gap: 12px; min-width: 0; }
.town-block-main h2 { margin: 0; }
.town-block-canvas { height: min(62vh, 560px); border: 1px solid var(--line); border-radius: 6px; overflow: hidden; background: #1a211c; }
.town-block-columns { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: 12px; align-items: start; }
.town-plan { display: block; border-radius: 3px; flex: none; }
@media (max-width: 1000px) { .town-blocks, .town-block-columns { grid-template-columns: 1fr; } .town-block-list { position: static; max-height: none; } }
.globe-main { display: grid; gap: 12px; min-width: 0; align-content: start; }
.globe-main > .panel { margin-bottom: 0; }
.globe-editor textarea { display: block; width: 100%; min-height: 460px; margin: 8px 0; padding: 8px; font: .78rem/1.45 ui-monospace, SFMono-Regular, monospace; color: var(--text); background: var(--bg); border: 1px solid var(--line); border-radius: 4px; resize: vertical; }
.globe-editor .actions label { display: grid; gap: 3px; color: var(--muted); font-size: .86rem; }
.globe-tabs { display: flex; flex-wrap: wrap; gap: 6px; margin: 12px 0 8px; }
.globe-tabs button[aria-pressed="true"] { color: var(--accent); border-color: var(--accent); background: #392e23; }
.globe-picture { margin: 0; }
.globe-picture img { display: block; width: 100%; height: auto; border-radius: 5px; background: #0d1110; }
.globe-runs li { display: grid; font-size: .86rem; }
.globe-runs a[aria-current] { color: var(--text); font-weight: 600; }
.globe-error { color: #ffb5ac; white-space: pre-wrap; font-size: .86rem; margin: 0; }
.globe-controls input:not([type="checkbox"]), .globe-controls select { width: 100%; min-width: 0; }
}
`;var X=class extends Error{status;issues;constructor(t,n,r=[]){super(t),this.name="ApiError",this.status=n,this.issues=r}},te="",he="",xe=[];async function ve(e,t){te=e.replace(/\/+$/,""),he=t.replace(/\/+$/,""),xe=(await ne(be("/api/mounts"),{})).mounts}var be=e=>e.startsWith("/")?te+e:e,tt=e=>he+e;function ee(e){if(typeof e=="string")return e.startsWith("/")&&xe.some(t=>e.startsWith(t))?te+e:e;if(Array.isArray(e))return e.map(ee);if(e&&typeof e=="object"){let t={};for(let[n,r]of Object.entries(e))t[n]=ee(r);return t}return e}async function ne(e,t){let{method:n="GET",body:r,signal:i}=t,o={method:n,signal:i};r!==void 0&&(o.headers={"Content-Type":"application/json"},o.body=JSON.stringify(r));let s=await fetch(e,o),l={};try{l=await s.json()}catch{}if(!s.ok){let c=typeof l.error=="string"?l.error:`Request failed (${s.status})`,p=Array.isArray(l.issues)?l.issues:[];throw new X(c,s.status,p)}return l}async function xt(e,t={}){return ee(await ne(be(e),t))}function vt(e,t={}){return ne(tt(e),t)}function bt(e){return e instanceof DOMException&&e.name==="AbortError"}var G,g,Ce,nt,R,we,Pe,Se,Ee,ae,re,oe,Ue,M={},ze=[],rt=/acit|ex(?:s|g|n|p|$)|rph|grid|ows|mnc|ntw|ine[ch]|zoo|^ord|itera/i,K=Array.isArray;function S(e,t){for(var n in t)e[n]=t[n];return e}function se(e){e&&e.parentNode&&e.parentNode.removeChild(e)}function ot(e,t,n){var r,i,o,s={};for(o in t)o=="key"?r=t[o]:o=="ref"?i=t[o]:s[o]=t[o];if(arguments.length>2&&(s.children=arguments.length>3?G.call(arguments,2):n),typeof e=="function"&&e.defaultProps!=null)for(o in e.defaultProps)s[o]===void 0&&(s[o]=e.defaultProps[o]);return V(e,s,r,i,null)}function V(e,t,n,r,i){var o={type:e,props:t,key:n,ref:r,__k:null,__:null,__b:0,__e:null,__c:null,constructor:void 0,__v:i??++Ce,__i:-1,__u:0};return i==null&&g.vnode!=null&&g.vnode(o),o}function A(e){return e.children}function q(e,t){this.props=e,this.context=t}function H(e,t){if(t==null)return e.__?H(e.__,e.__i+1):null;for(var n;t<e.__k.length;t++)if((n=e.__k[t])!=null&&n.__e!=null)return n.__e;return typeof e.type=="function"?H(e):null}function Re(e){var t,n;if((e=e.__)!=null&&e.__c!=null){for(e.__e=e.__c.base=null,t=0;t<e.__k.length;t++)if((n=e.__k[t])!=null&&n.__e!=null){e.__e=e.__c.base=n.__e;break}return Re(e)}}function ie(e){(!e.__d&&(e.__d=!0)&&R.push(e)&&!B.__r++||we!==g.debounceRendering)&&((we=g.debounceRendering)||Pe)(B)}function B(){for(var e,t,n,r,i,o,s,l=1;R.length;)R.length>l&&R.sort(Se),e=R.shift(),l=R.length,e.__d&&(n=void 0,i=(r=(t=e).__v).__e,o=[],s=[],t.__P&&((n=S({},r)).__v=r.__v+1,g.vnode&&g.vnode(n),le(t.__P,n,r,t.__n,t.__P.namespaceURI,32&r.__u?[i]:null,o,i??H(r),!!(32&r.__u),s),n.__v=r.__v,n.__.__k[n.__i]=n,Ae(o,n,s),n.__e!=i&&Re(n)));B.__r=0}function Te(e,t,n,r,i,o,s,l,c,p,d){var a,_,u,v,y,b,f=r&&r.__k||ze,m=t.length;for(c=it(n,t,f,c,m),a=0;a<m;a++)(u=n.__k[a])!=null&&(_=u.__i===-1?M:f[u.__i]||M,u.__i=a,b=le(e,u,_,i,o,s,l,c,p,d),v=u.__e,u.ref&&_.ref!=u.ref&&(_.ref&&pe(_.ref,null,u),d.push(u.ref,u.__c||v,u)),y==null&&v!=null&&(y=v),4&u.__u||_.__k===u.__k?c=He(u,c,e):typeof u.type=="function"&&b!==void 0?c=b:v&&(c=v.nextSibling),u.__u&=-7);return n.__e=y,c}function it(e,t,n,r,i){var o,s,l,c,p,d=n.length,a=d,_=0;for(e.__k=new Array(i),o=0;o<i;o++)(s=t[o])!=null&&typeof s!="boolean"&&typeof s!="function"?(c=o+_,(s=e.__k[o]=typeof s=="string"||typeof s=="number"||typeof s=="bigint"||s.constructor==String?V(null,s,null,null,null):K(s)?V(A,{children:s},null,null,null):s.constructor===void 0&&s.__b>0?V(s.type,s.props,s.key,s.ref?s.ref:null,s.__v):s).__=e,s.__b=e.__b+1,l=null,(p=s.__i=at(s,n,c,a))!==-1&&(a--,(l=n[p])&&(l.__u|=2)),l==null||l.__v===null?(p==-1&&(i>d?_--:i<d&&_++),typeof s.type!="function"&&(s.__u|=4)):p!=c&&(p==c-1?_--:p==c+1?_++:(p>c?_--:_++,s.__u|=4))):e.__k[o]=null;if(a)for(o=0;o<d;o++)(l=n[o])!=null&&(2&l.__u)==0&&(l.__e==r&&(r=H(l)),Ne(l,l));return r}function He(e,t,n){var r,i;if(typeof e.type=="function"){for(r=e.__k,i=0;r&&i<r.length;i++)r[i]&&(r[i].__=e,t=He(r[i],t,n));return t}e.__e!=t&&(t&&e.type&&!n.contains(t)&&(t=H(e)),n.insertBefore(e.__e,t||null),t=e.__e);do t=t&&t.nextSibling;while(t!=null&&t.nodeType==8);return t}function at(e,t,n,r){var i,o,s=e.key,l=e.type,c=t[n];if(c===null&&e.key==null||c&&s==c.key&&l===c.type&&(2&c.__u)==0)return n;if(r>(c!=null&&(2&c.__u)==0?1:0))for(i=n-1,o=n+1;i>=0||o<t.length;){if(i>=0){if((c=t[i])&&(2&c.__u)==0&&s==c.key&&l===c.type)return i;i--}if(o<t.length){if((c=t[o])&&(2&c.__u)==0&&s==c.key&&l===c.type)return o;o++}}return-1}function ye(e,t,n){t[0]=="-"?e.setProperty(t,n??""):e[t]=n==null?"":typeof n!="number"||rt.test(t)?n:n+"px"}function W(e,t,n,r,i){var o;e:if(t=="style")if(typeof n=="string")e.style.cssText=n;else{if(typeof r=="string"&&(e.style.cssText=r=""),r)for(t in r)n&&t in n||ye(e.style,t,"");if(n)for(t in n)r&&n[t]===r[t]||ye(e.style,t,n[t])}else if(t[0]=="o"&&t[1]=="n")o=t!=(t=t.replace(Ee,"$1")),t=t.toLowerCase()in e||t=="onFocusOut"||t=="onFocusIn"?t.toLowerCase().slice(2):t.slice(2),e.l||(e.l={}),e.l[t+o]=n,n?r?n.t=r.t:(n.t=ae,e.addEventListener(t,o?oe:re,o)):e.removeEventListener(t,o?oe:re,o);else{if(i=="http://www.w3.org/2000/svg")t=t.replace(/xlink(H|:h)/,"h").replace(/sName$/,"s");else if(t!="width"&&t!="height"&&t!="href"&&t!="list"&&t!="form"&&t!="tabIndex"&&t!="download"&&t!="rowSpan"&&t!="colSpan"&&t!="role"&&t!="popover"&&t in e)try{e[t]=n??"";break e}catch{}typeof n=="function"||(n==null||n===!1&&t[4]!="-"?e.removeAttribute(t):e.setAttribute(t,t=="popover"&&n==1?"":n))}}function ke(e){return function(t){if(this.l){var n=this.l[t.type+e];if(t.u==null)t.u=ae++;else if(t.u<n.t)return;return n(g.event?g.event(t):t)}}}function le(e,t,n,r,i,o,s,l,c,p){var d,a,_,u,v,y,b,f,m,N,E,F,L,me,O,j,Q,k=t.type;if(t.constructor!==void 0)return null;128&n.__u&&(c=!!(32&n.__u),o=[l=t.__e=n.__e]),(d=g.__b)&&d(t);e:if(typeof k=="function")try{if(f=t.props,m="prototype"in k&&k.prototype.render,N=(d=k.contextType)&&r[d.__c],E=d?N?N.props.value:d.__:r,n.__c?b=(a=t.__c=n.__c).__=a.__E:(m?t.__c=a=new k(f,E):(t.__c=a=new q(f,E),a.constructor=k,a.render=lt),N&&N.sub(a),a.props=f,a.state||(a.state={}),a.context=E,a.__n=r,_=a.__d=!0,a.__h=[],a._sb=[]),m&&a.__s==null&&(a.__s=a.state),m&&k.getDerivedStateFromProps!=null&&(a.__s==a.state&&(a.__s=S({},a.__s)),S(a.__s,k.getDerivedStateFromProps(f,a.__s))),u=a.props,v=a.state,a.__v=t,_)m&&k.getDerivedStateFromProps==null&&a.componentWillMount!=null&&a.componentWillMount(),m&&a.componentDidMount!=null&&a.__h.push(a.componentDidMount);else{if(m&&k.getDerivedStateFromProps==null&&f!==u&&a.componentWillReceiveProps!=null&&a.componentWillReceiveProps(f,E),!a.__e&&(a.shouldComponentUpdate!=null&&a.shouldComponentUpdate(f,a.__s,E)===!1||t.__v==n.__v)){for(t.__v!=n.__v&&(a.props=f,a.state=a.__s,a.__d=!1),t.__e=n.__e,t.__k=n.__k,t.__k.some(function($){$&&($.__=t)}),F=0;F<a._sb.length;F++)a.__h.push(a._sb[F]);a._sb=[],a.__h.length&&s.push(a);break e}a.componentWillUpdate!=null&&a.componentWillUpdate(f,a.__s,E),m&&a.componentDidUpdate!=null&&a.__h.push(function(){a.componentDidUpdate(u,v,y)})}if(a.context=E,a.props=f,a.__P=e,a.__e=!1,L=g.__r,me=0,m){for(a.state=a.__s,a.__d=!1,L&&L(t),d=a.render(a.props,a.state,a.context),O=0;O<a._sb.length;O++)a.__h.push(a._sb[O]);a._sb=[]}else do a.__d=!1,L&&L(t),d=a.render(a.props,a.state,a.context),a.state=a.__s;while(a.__d&&++me<25);a.state=a.__s,a.getChildContext!=null&&(r=S(S({},r),a.getChildContext())),m&&!_&&a.getSnapshotBeforeUpdate!=null&&(y=a.getSnapshotBeforeUpdate(u,v)),j=d,d!=null&&d.type===A&&d.key==null&&(j=Ie(d.props.children)),l=Te(e,K(j)?j:[j],t,n,r,i,o,s,l,c,p),a.base=t.__e,t.__u&=-161,a.__h.length&&s.push(a),b&&(a.__E=a.__=null)}catch($){if(t.__v=null,c||o!=null)if($.then){for(t.__u|=c?160:128;l&&l.nodeType==8&&l.nextSibling;)l=l.nextSibling;o[o.indexOf(l)]=null,t.__e=l}else for(Q=o.length;Q--;)se(o[Q]);else t.__e=n.__e,t.__k=n.__k;g.__e($,t,n)}else o==null&&t.__v==n.__v?(t.__k=n.__k,t.__e=n.__e):l=t.__e=st(n.__e,t,n,r,i,o,s,c,p);return(d=g.diffed)&&d(t),128&t.__u?void 0:l}function Ae(e,t,n){for(var r=0;r<n.length;r++)pe(n[r],n[++r],n[++r]);g.__c&&g.__c(t,e),e.some(function(i){try{e=i.__h,i.__h=[],e.some(function(o){o.call(i)})}catch(o){g.__e(o,i.__v)}})}function Ie(e){return typeof e!="object"||e==null?e:K(e)?e.map(Ie):S({},e)}function st(e,t,n,r,i,o,s,l,c){var p,d,a,_,u,v,y,b=n.props,f=t.props,m=t.type;if(m=="svg"?i="http://www.w3.org/2000/svg":m=="math"?i="http://www.w3.org/1998/Math/MathML":i||(i="http://www.w3.org/1999/xhtml"),o!=null){for(p=0;p<o.length;p++)if((u=o[p])&&"setAttribute"in u==!!m&&(m?u.localName==m:u.nodeType==3)){e=u,o[p]=null;break}}if(e==null){if(m==null)return document.createTextNode(f);e=document.createElementNS(i,m,f.is&&f),l&&(g.__m&&g.__m(t,o),l=!1),o=null}if(m===null)b===f||l&&e.data===f||(e.data=f);else{if(o=o&&G.call(e.childNodes),b=n.props||M,!l&&o!=null)for(b={},p=0;p<e.attributes.length;p++)b[(u=e.attributes[p]).name]=u.value;for(p in b)if(u=b[p],p!="children"){if(p=="dangerouslySetInnerHTML")a=u;else if(!(p in f)){if(p=="value"&&"defaultValue"in f||p=="checked"&&"defaultChecked"in f)continue;W(e,p,null,u,i)}}for(p in f)u=f[p],p=="children"?_=u:p=="dangerouslySetInnerHTML"?d=u:p=="value"?v=u:p=="checked"?y=u:l&&typeof u!="function"||b[p]===u||W(e,p,u,b[p],i);if(d)l||a&&(d.__html===a.__html||d.__html===e.innerHTML)||(e.innerHTML=d.__html),t.__k=[];else if(a&&(e.innerHTML=""),Te(t.type==="template"?e.content:e,K(_)?_:[_],t,n,r,m=="foreignObject"?"http://www.w3.org/1999/xhtml":i,o,s,o?o[0]:n.__k&&H(n,0),l,c),o!=null)for(p=o.length;p--;)se(o[p]);l||(p="value",m=="progress"&&v==null?e.removeAttribute("value"):v!==void 0&&(v!==e[p]||m=="progress"&&!v||m=="option"&&v!==b[p])&&W(e,p,v,b[p],i),p="checked",y!==void 0&&y!==e[p]&&W(e,p,y,b[p],i))}return e}function pe(e,t,n){try{if(typeof e=="function"){var r=typeof e.__u=="function";r&&e.__u(),r&&t==null||(e.__u=e(t))}else e.current=t}catch(i){g.__e(i,n)}}function Ne(e,t,n){var r,i;if(g.unmount&&g.unmount(e),(r=e.ref)&&(r.current&&r.current!==e.__e||pe(r,null,t)),(r=e.__c)!=null){if(r.componentWillUnmount)try{r.componentWillUnmount()}catch(o){g.__e(o,t)}r.base=r.__P=null}if(r=e.__k)for(i=0;i<r.length;i++)r[i]&&Ne(r[i],t,n||typeof e.type!="function");n||se(e.__e),e.__c=e.__=e.__e=void 0}function lt(e,t,n){return this.constructor(e,n)}function ce(e,t,n){var r,i,o,s;t==document&&(t=document.documentElement),g.__&&g.__(e,t),i=(r=typeof n=="function")?null:n&&n.__k||t.__k,o=[],s=[],le(t,e=(!r&&n||t).__k=ot(A,null,[e]),i||M,M,t.namespaceURI,!r&&n?[n]:i?null:t.firstChild?G.call(t.childNodes):null,o,!r&&n?n:i?i.__e:t.firstChild,r,s),Ae(o,e,s)}function yt(e){function t(n){var r,i;return this.getChildContext||(r=new Set,(i={})[t.__c]=this,this.getChildContext=function(){return i},this.componentWillUnmount=function(){r=null},this.shouldComponentUpdate=function(o){this.props.value!==o.value&&r.forEach(function(s){s.__e=!0,ie(s)})},this.sub=function(o){r.add(o);var s=o.componentWillUnmount;o.componentWillUnmount=function(){r&&r.delete(o),s&&s.call(o)}}),n.children}return t.__c="__cC"+Ue++,t.__=e,t.Provider=t.__l=(t.Consumer=function(n,r){return n.children(r)}).contextType=t,t}G=ze.slice,g={__e:function(e,t,n,r){for(var i,o,s;t=t.__;)if((i=t.__c)&&!i.__)try{if((o=i.constructor)&&o.getDerivedStateFromError!=null&&(i.setState(o.getDerivedStateFromError(e)),s=i.__d),i.componentDidCatch!=null&&(i.componentDidCatch(e,r||{}),s=i.__d),s)return i.__E=i}catch(l){e=l}throw e}},Ce=0,nt=function(e){return e!=null&&e.constructor==null},q.prototype.setState=function(e,t){var n;n=this.__s!=null&&this.__s!==this.state?this.__s:this.__s=S({},this.state),typeof e=="function"&&(e=e(S({},n),this.props)),e&&S(n,e),e!=null&&this.__v&&(t&&this._sb.push(t),ie(this))},q.prototype.forceUpdate=function(e){this.__v&&(this.__e=!0,e&&this.__h.push(e),ie(this))},q.prototype.render=A,R=[],Pe=typeof Promise=="function"?Promise.prototype.then.bind(Promise.resolve()):setTimeout,Se=function(e,t){return e.__v.__b-t.__v.__b},B.__r=0,Ee=/(PointerCapture)$|Capture$/i,ae=0,re=ke(!1),oe=ke(!0),Ue=0;var I,h,ue,Le,Y=0,Ve=[],x=g,je=x.__b,$e=x.__r,Me=x.diffed,De=x.__c,Fe=x.unmount,Oe=x.__;function Z(e,t){x.__h&&x.__h(h,e,Y||t),Y=0;var n=h.__H||(h.__H={__:[],__h:[]});return e>=n.__.length&&n.__.push({}),n.__[e]}function qe(e){return Y=1,pt(Ke,e)}function pt(e,t,n){var r=Z(I++,2);if(r.t=e,!r.__c&&(r.__=[n?n(t):Ke(void 0,t),function(l){var c=r.__N?r.__N[0]:r.__[0],p=r.t(c,l);c!==p&&(r.__N=[p,r.__[1]],r.__c.setState({}))}],r.__c=h,!h.__f)){var i=function(l,c,p){if(!r.__c.__H)return!0;var d=r.__c.__H.__.filter(function(_){return!!_.__c});if(d.every(function(_){return!_.__N}))return!o||o.call(this,l,c,p);var a=r.__c.props!==l;return d.forEach(function(_){if(_.__N){var u=_.__[0];_.__=_.__N,_.__N=void 0,u!==_.__[0]&&(a=!0)}}),o&&o.call(this,l,c,p)||a};h.__f=!0;var o=h.shouldComponentUpdate,s=h.componentWillUpdate;h.componentWillUpdate=function(l,c,p){if(this.__e){var d=o;o=void 0,i(l,c,p),o=d}s&&s.call(this,l,c,p)},h.shouldComponentUpdate=i}return r.__N||r.__}function Be(e,t){var n=Z(I++,3);!x.__s&&Ge(n.__H,t)&&(n.__=e,n.u=t,h.__H.__h.push(n))}function Pt(e){return Y=5,ct(function(){return{current:e}},[])}function ct(e,t){var n=Z(I++,7);return Ge(n.__H,t)&&(n.__=e(),n.__H=t,n.__h=e),n.__}function St(e){var t=h.context[e.__c],n=Z(I++,9);return n.c=e,t?(n.__==null&&(n.__=!0,t.sub(h)),t.props.value):e.__}function ut(){for(var e;e=Ve.shift();)if(e.__P&&e.__H)try{e.__H.__h.forEach(J),e.__H.__h.forEach(de),e.__H.__h=[]}catch(t){e.__H.__h=[],x.__e(t,e.__v)}}x.__b=function(e){h=null,je&&je(e)},x.__=function(e,t){e&&t.__k&&t.__k.__m&&(e.__m=t.__k.__m),Oe&&Oe(e,t)},x.__r=function(e){$e&&$e(e),I=0;var t=(h=e.__c).__H;t&&(ue===h?(t.__h=[],h.__h=[],t.__.forEach(function(n){n.__N&&(n.__=n.__N),n.u=n.__N=void 0})):(t.__h.forEach(J),t.__h.forEach(de),t.__h=[],I=0)),ue=h},x.diffed=function(e){Me&&Me(e);var t=e.__c;t&&t.__H&&(t.__H.__h.length&&(Ve.push(t)!==1&&Le===x.requestAnimationFrame||((Le=x.requestAnimationFrame)||dt)(ut)),t.__H.__.forEach(function(n){n.u&&(n.__H=n.u),n.u=void 0})),ue=h=null},x.__c=function(e,t){t.some(function(n){try{n.__h.forEach(J),n.__h=n.__h.filter(function(r){return!r.__||de(r)})}catch(r){t.some(function(i){i.__h&&(i.__h=[])}),t=[],x.__e(r,n.__v)}}),De&&De(e,t)},x.unmount=function(e){Fe&&Fe(e);var t,n=e.__c;n&&n.__H&&(n.__H.__.forEach(function(r){try{J(r)}catch(i){t=i}}),n.__H=void 0,t&&x.__e(t,n.__v))};var We=typeof requestAnimationFrame=="function";function dt(e){var t,n=function(){clearTimeout(r),We&&cancelAnimationFrame(t),setTimeout(e)},r=setTimeout(n,100);We&&(t=requestAnimationFrame(n))}function J(e){var t=h,n=e.__c;typeof n=="function"&&(e.__c=void 0,n()),h=t}function de(e){var t=h;e.__c=e.__(),h=t}function Ge(e,t){return!e||e.length!==t.length||t.some(function(n,r){return n!==e[r]})}function Ke(e,t){return typeof t=="function"?t(e):t}var C=null,T="",Ye=null,Je="__wanderingCmsMounted",_e=new Set;function Ze(e,t){C={pluginId:e.pluginId,siblings:new Set([e.pluginId,...t]),navigate:e.navigate,openPlugin:e.openPlugin},T=e.route;let n=window;return Ye=n[Je]?null:e.route,n[Je]=!0,e.onRouteChange(r=>Qe(r,!0))}var zt=e=>Ye===e;function _t(e){return _e.add(e),()=>_e.delete(e)}function Qe(e,t=!1,n=!1){T=e,t||C?.navigate(e,{replace:n});for(let r of _e)r(e)}function Xe(e,t,n=!1){!C||e===C.pluginId?Qe(t,!1,n):C.openPlugin(e,t,{replace:n})}function Rt(){let[e,t]=qe(T);return Be(()=>(t(T),_t(t)),[]),e}function D(e,t){let n=new URLSearchParams(location.search),r=new URLSearchParams;for(let i of["p","wt"]){let o=n.get(i);o&&r.set(i,o)}return r.set("tab",`plugin:${e}`),t&&r.set("view",t),`?${r}`}function ge(e){if(!C)return null;let t=new URL(e,location.href);if(t.origin!==location.origin||t.pathname!==location.pathname)return null;let n=new URLSearchParams(location.search),r=t.searchParams;if((r.get("p")??"")!==(n.get("p")??"")||(r.get("wt")??"")!==(n.get("wt")??""))return null;let i=r.get("tab")??"",o=i.startsWith("plugin:")?i.slice(7):"";return C.siblings.has(o)?{pluginId:o,view:r.get("view")??""}:null}function Tt(e){let t=ge(e);!C||!t||t.pluginId!==C.pluginId||t.view===T||(T=t.view,C.navigate(T,{replace:!0}))}function Ht(e,t=!1){let n=ge(e);n?Xe(n.pluginId,n.view,t):location.href=e}function fe(e){if(e.defaultPrevented||e.button!==0||e.metaKey||e.ctrlKey||e.shiftKey||e.altKey)return;let t=e.target?.closest?.("a[href]");if(!t||t.target&&t.target!=="_self"||t.hasAttribute("download"))return;let n=ge(t.href);n&&(e.preventDefault(),Xe(n.pluginId,n.view))}var gt="wandering-cms";async function jt(e,t,n,r){let i=Ze(t,n.siblings);await ve(t.extBase,t.apiBase);let o=document.createElement("style");o.textContent=n.css;let s=document.createElement("div");return s.className=[gt,n.className].filter(Boolean).join(" "),s.addEventListener("click",fe),e.replaceChildren(o,s),ce(r(),s),()=>{i(),ce(null,s),s.removeEventListener("click",fe)}}var ft=0;function w(e,t,n,r,i,o){t||(t={});var s,l,c=t;if("ref"in c)for(l in c={},t)l=="ref"?s=t[l]:c[l]=t[l];var p={type:e,props:c,key:n,ref:s,__k:null,__:null,__b:0,__e:null,__c:null,constructor:void 0,__v:--ft,__i:-1,__u:0,__source:i,__self:o};if(typeof e=="function"&&(s=e.defaultProps))for(l in s)c[l]===void 0&&(c[l]=s[l]);return g.vnode&&g.vnode(p),p}var U={world:"world",towns:"towns",globe:"globe",inspector:"wandering-inspector"},Wt=Object.values(U);function Vt(e){switch(e){case"town-blocks":case"golden-towns":return U.towns;case"globe":return U.globe;default:return U.world}}var z=e=>encodeURIComponent(e),P=e=>D(U.world,e),qt=e=>P(`/cave/${z(e)}`),Bt=()=>P("/caves"),Gt=e=>P(e?`/atlas/${z(e)}`:"/atlas"),Kt=()=>P("/underground"),Jt=e=>P(e?`/traversal/${z(e)}`:"/traversal"),Yt=e=>P(e===void 0?"/towers":`/towers/${e}`),Zt=e=>P(e===void 0?"/canyon-structures":`/canyon-structures/${e}`),Qt=e=>D(U.towns,e?`/town-blocks/${z(e)}`:"/town-blocks"),Xt=e=>D(U.towns,e?`/golden-towns/${z(e)}`:"/golden-towns"),en=()=>P("/influences"),tn=e=>D(U.globe,e?`/globe/${z(e)}`:"/globe"),nn=e=>P(e?`/relief/${Math.round(e.x)},${Math.round(e.z)},${Math.round(e.km)}`:"/relief"),rn=(e,t)=>P(`/system/${z(e)}/${z(t)}`);function on(e){let[t,...n]=e.replace(/^[#/]+/,"").split("/"),r=decodeURIComponent(n.join("/"));switch(t){case"atlas":return{page:"atlas",ref:r||void 0};case"caves":return{page:"caves"};case"cave":return{page:"cave",id:r};case"underground":return{page:"underground"};case"traversal":return r?{page:"spot",name:r}:{page:"traversal"};case"influences":return{page:"influences"};case"relief":{let[i,o,s]=r.split(",").map(Number);return{page:"relief",view:[i,o,s].every(Number.isFinite)&&s>0?{x:i,z:o,km:s}:void 0}}case"towers":return r?{page:"tower",index:Number(r)}:{page:"towers"};case"canyon-structures":return r?{page:"canyon-structure",index:Number(r)}:{page:"canyon-structures"};case"town-blocks":return{page:"town-blocks",key:r||void 0};case"golden-towns":return{page:"golden-towns",slug:r||void 0};case"globe":return{page:"globe",folder:r||void 0};case"system":{let i=decodeURIComponent(n[0]??"fine"),o=decodeURIComponent(n.slice(1).join("/"));return{page:"system",level:i,id:o}}default:return null}}function an(e){switch(e.page){case"cave":return"caves";case"system":return"underground";case"spot":return"traversal";case"tower":return"towers";case"canyon-structure":return"canyon-structures";default:return e.page}}function ln({title:e,intro:t,action:n}){return w("header",{class:"page-heading",children:[w("div",{children:[w("h1",{children:e}),t?w("p",{children:t}):null]}),n??null]})}function pn({href:e,label:t}){return w("a",{class:"breadcrumb",href:e,children:t})}function cn({facts:e}){let t=Object.entries(e).filter(([,n])=>n!=null&&n!=="");return t.length?w("dl",{class:"facts",children:t.map(([n,r])=>w("div",{children:[w("dt",{children:n}),w("dd",{children:typeof r=="boolean"?r?"Yes":"No":String(r)})]},n))}):null}function un({children:e}){return w("p",{class:"empty",children:e})}function dn({value:e}){return w("pre",{class:"json",children:JSON.stringify(e,null,2)})}export{ht as a,A as b,yt as c,be as d,xt as e,vt as f,bt as g,qe as h,Be as i,Pt as j,ct as k,St as l,zt as m,Qe as n,Xe as o,Rt as p,D as q,Tt as r,Ht as s,jt as t,w as u,U as v,Wt as w,Vt as x,qt as y,Bt as z,Gt as A,Kt as B,Jt as C,Yt as D,Zt as E,Qt as F,Xt as G,en as H,tn as I,nn as J,rn as K,on as L,an as M,ln as N,pn as O,cn as P,un as Q,dn as R};
