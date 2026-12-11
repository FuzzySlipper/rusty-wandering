/* @asset-studio 1fcaaf8fe8c7 */
import{j as Je,k as Ze}from"./chunk-SSDHHCFO.mjs";import{Da as Xe,F as se,G as Ie,H as Ke,K as N,M as ce,Na as Ye,R as Ue,S as Y,Ua as Qe,V as z,Wa as qe,b as Le,da as Be,f as Fe,ga as je,i as $e,ka as Ve,l as Ge,m as Pe,n as X,pa as ue,w as Ne,y as Oe}from"./chunk-MD7FHABM.mjs";import"./chunk-YE5UD5OH.mjs";var i=1/1e3,lt=1053714,st=45,Q=4096,ct=[.17,.33,.38],ut=100,dt=5e3,mt=4,ft=16765286,ht=[.78,.44,.79],gt=6,vt=140,xt=1.6,pt=20,wt=100,Et=48,et=80,Tt=6,O=[[12,512],[25,256],[50,128],[1/0,64]],bt=[[300,1],[700,5],[1/0,0]],yt=400,Rt=12,kt=150,St=200,J=`
  uniform sampler2D heightTex; uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius;
  uniform sampler2D maskTex; uniform float maskLow; uniform float maskCount; uniform float tileSpacing;
  float walkedAt(vec2 world) {
    vec2 tile = floor(world / tileSpacing + 0.5) - maskLow;
    if (tile.x < 0.0 || tile.y < 0.0 || tile.x >= maskCount || tile.y >= maskCount) return 0.0;
    return texture2D(maskTex, (tile + 0.5) / maskCount).r;
  }`,rt=`
  uniform sampler2D drapeTex; uniform sampler2D overlayTex; uniform int bands; uniform float normalStep; uniform float gridShown;
  // The grid references' lines (#11265): squares, then each tenth, hundredth and thousandth of one, each drawn a pixel or
  // so wide where its lines stand far enough apart on screen and fading out before they crowd.
  vec3 gridLines(vec3 col, vec2 worldMetres) {
    if (gridShown < 0.5) return col;
    vec2 g = (worldMetres - ${(-286720).toFixed(1)}) / ${16384 .toFixed(1)};
    if (g.x < 0.0 || g.y < 0.0 || g.x > ${35 .toFixed(1)} || g.y > ${35 .toFixed(1)}) return col;
    float scale = 1.0;
    for (int k = 0; k < 4; k++) {
      vec2 c = g * scale;
      vec2 width = max(fwidth(c), vec2(1e-6));
      vec2 away = abs(fract(c - 0.5) - 0.5) / width;
      float line = 1.0 - min(min(away.x, away.y) / 1.2, 1.0);
      float room = 1.0 - smoothstep(0.06, 0.2, max(width.x, width.y));
      col = mix(col, vec3(1.0, 0.95, 0.82), line * room * (k == 0 ? 0.85 : 0.5));
      scale *= 10.0;
    }
    return col;
  }
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${ct.join(", ")});
    float t = clamp(h / ${dt.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${ut.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
  }
  vec3 shade(vec2 tex, vec2 worldMetres, float h) {
    // Slopes read over the grid's own cell, so a coarse grid far off is not speckled by detail it does not draw.
    float t = normalStep / n;
    float hl = max(texture2D(heightTex, tex - vec2(t, 0.0)).r, water), hr = max(texture2D(heightTex, tex + vec2(t, 0.0)).r, water);
    float hu = max(texture2D(heightTex, tex - vec2(0.0, t)).r, water), hd = max(texture2D(heightTex, tex + vec2(0.0, t)).r, water);
    vec3 normal = normalize(vec3(-(hr - hl) * exag / (2.0 * spacing * normalStep), 1.0, -(hd - hu) * exag / (2.0 * spacing * normalStep)));
    float light = 0.35 + 0.75 * max(dot(normal, normalize(vec3(-0.6, 0.75, -0.45))), 0.0);
    vec2 world = (worldMetres + radius) / (2.0 * radius);
    vec3 col = bands == 1 ? heightBands(h) : texture2D(drapeTex, world).rgb;
    vec4 over = texture2D(overlayTex, world);
    return gridLines(mix(col * light, over.rgb, over.a), worldMetres);
  }`,Mt=`${J}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vTex = vec2(uv.x, 1.0 - uv.y) * (n - 1.0) / n + 0.5 / n;
    float h = texture2D(heightTex, vTex).r;
    vHeight = h;
    vec3 p = position;
    p.y = max(h, water) * exag * ${i};
    vec4 w = modelMatrix * vec4(p, 1.0);
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,Ht=`${J}${rt}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vec2 world = vWorld.xz / ${i};
    if (walkedAt(world) > 0.5) discard;
    gl_FragColor = vec4(shade(vTex, world, vHeight), 1.0);
  }`,At=`${J}
  uniform sampler2D rasterTex; uniform float rasterN; uniform float gridCell;
  attribute vec2 tex; attribute float skirt; attribute vec2 outward;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  float rasterCorner(vec2 pixel) { return max(texture2D(rasterTex, (pixel + 0.5) / rasterN).r, water); }
  // Two flat triangles a cell, split from its south-west corner to its north-east (three.js PlaneGeometry), corners clamped to the water.
  float rasterAt(vec2 world) {
    vec2 g = clamp((world + radius) / (2.0 * radius) * rasterN - 0.5, vec2(0.0), vec2(rasterN - 1.0));
    vec2 base = min(floor(g), vec2(rasterN - 2.0));
    vec2 f = g - base;
    float h00 = rasterCorner(base), h10 = rasterCorner(base + vec2(1.0, 0.0));
    float h01 = rasterCorner(base + vec2(0.0, 1.0)), h11 = rasterCorner(base + vec2(1.0, 1.0));
    return f.x + f.y <= 1.0 ? h00 + f.x * (h10 - h00) + f.y * (h01 - h00) : h11 + (1.0 - f.x) * (h01 - h11) + (1.0 - f.y) * (h10 - h11);
  }
  // The drawn raster's lowest and highest along the edge, reach metres either side: at the stretch's ends and wherever it
  // crosses a cell's edge or diagonal, between which the drawn raster is flat. A stretch never spans more than three cells.
  vec2 rasterSpan(vec2 world, vec2 along, float reach) {
    float cell = 2.0 * radius / rasterN;
    vec2 g = (world + radius) / (2.0 * radius) * rasterN - 0.5;
    float run = dot(g, along), across = dot(g, vec2(1.0) - along);
    float acrossFraction = across - floor(across);
    float lo = run - reach / cell, hi = run + reach / cell;
    float h = rasterAt(world), low = h, high = h;
    h = rasterAt(world - along * reach); low = min(low, h); high = max(high, h);
    h = rasterAt(world + along * reach); low = min(low, h); high = max(high, h);
    for (int k = 0; k < 4; k++) {
      float edge = floor(lo) + float(k);
      float diagonal = edge + 1.0 - acrossFraction;
      if (edge > lo && edge < hi) { h = rasterAt(world + along * (edge - run) * cell); low = min(low, h); high = max(high, h); }
      if (diagonal > lo && diagonal < hi) { h = rasterAt(world + along * (diagonal - run) * cell); low = min(low, h); high = max(high, h); }
    }
    return vec2(low, high);
  }
  void main() {
    vTex = tex * (n - 1.0) / n + 0.5 / n;
    float h = max(texture2D(heightTex, vTex).r, water);
    vec4 w = modelMatrix * vec4(position, 1.0);
    vec2 world = w.xz / ${i};
    vSeam = 0.0;
    vSkirt = skirt > 0.5 ? 1.0 : 0.0;
    float y = h;
    if (skirt > 0.5) {
      bool rasterBeside = walkedAt(world + outward * 2.0) < 0.5;
      vec2 span = rasterBeside ? rasterSpan(world, vec2(abs(outward.y), abs(outward.x)), gridCell) : vec2(h);
      float top = max(h, span.y);
      float bottom = min(h, span.x) - ${gt.toFixed(1)};
      y = skirt < 1.5 ? top : bottom;
      vSeam = rasterBeside ? 1.0 : 0.0;
    }
    vHeight = h;
    w.y = y * exag * ${i};
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,Ct=`${J}${rt}
  uniform float seamMarked;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  void main() {
    vec2 world = vWorld.xz / ${i};
    vec3 col = shade(vTex, world, vHeight);
    if (vSkirt > 0.5) col *= 0.7;
    if (vSeam > 0.5 && seamMarked > 0.5) col = vec3(${ht.join(", ")});
    gl_FragColor = vec4(col, 1.0);
  }`;function Dt(m,f){let E=[],I=[],T=[],M=[],v=[],c=(l,u,x,b,p)=>(E.push((l/m-.5)*f,0,(u/m-.5)*f),I.push(l/m,u/m),T.push(x),M.push(b,p),E.length/3-1);for(let l=0;l<=m;l++)for(let u=0;u<=m;u++)c(u,l,0,0,0);let L=m+1;for(let l=0;l<m;l++)for(let u=0;u<m;u++){let x=l*L+u;v.push(x,x+L,x+1,x+1,x+L,x+L+1)}let H=[[l=>[l,0],0,-1],[l=>[m,l],1,0],[l=>[l,m],0,1],[l=>[0,l],-1,0]];for(let[l,u,x]of H){let b=null;for(let p=0;p<=m;p++){let[h,A]=l(p),S=[c(h,A,1,u,x),c(h,A,2,u,x)];b&&v.push(b[0],b[1],S[0],S[0],b[1],S[1]),b=S}}let k=new ce;return k.setAttribute("position",new N(E,3)),k.setAttribute("tex",new N(I,2)),k.setAttribute("skirt",new N(T,1)),k.setAttribute("outward",new N(M,2)),k.setIndex(v),k}function tt(m,f){let E=new z(m,f,f,X,Ge);return E.magFilter=E.minFilter=Fe,E.needsUpdate=!0,E}function Ft(m,f,E,I){let T=new Qe({antialias:!0});T.setPixelRatio(window.devicePixelRatio),m.replaceChildren(T.domElement);let M=new Ke;M.background=new Ie(lt);let v=new Xe(st,1,.01,5e3),c=new qe(v,T.domElement);c.enableDamping=!0,c.maxPolarAngle=Math.PI*.495,c.screenSpacePanning=!1,(e=>{let t=e.x*i,n=e.z*i,a=e.km;c.target.set(t,0,n),v.position.set(t-a*.35,a*.75,n+a*.6),c.update()})(I??{x:0,z:f*.15,km:f*2.4*i});let H=new z(new Uint8Array([0,0,0,0]),1,1);H.needsUpdate=!0;let k=document.createElement("canvas");k.width=k.height=Q;let l=new Be(k);l.flipY=!1;let u=new z(new Uint8Array(1),1,1,X);u.needsUpdate=!0;let x=new Uint8Array(1),b=0,p=1,h={drapeTex:{value:H},overlayTex:{value:l},exag:{value:6},water:{value:E},radius:{value:f},bands:{value:0},maskTex:{value:u},maskLow:{value:0},maskCount:{value:1},tileSpacing:{value:1},rasterTex:{value:H},rasterN:{value:1},seamMarked:{value:1},gridShown:{value:1}},A=new ue({vertexShader:Mt,fragmentShader:Ht,uniforms:{...h,heightTex:{value:H},n:{value:1},spacing:{value:1},normalStep:{value:1}}}),S=new Y(new ce,A);S.frustumCulled=!1,M.add(S);let K=new se;M.add(K);let Z=new se;M.add(Z);let fe=new je(.4,.4,1,8),he=new Ue({color:ft}),U=[],F=null,D=0,ee=null,_=null,ge=0,B=!0,R=()=>{B=!0},te=null,re=0,ve=()=>{if(!F)return;let e=Math.floor((c.target.x/i+f)/(f*2)*D),t=Math.floor((c.target.z/i+f)/(f*2)*D);if(e<0||t<0||e>=D||t>=D)return;let a=Math.max(F[t*D+e],E)*h.exag.value*i-c.target.y;c.target.y+=a,v.position.y+=a,c.update()},xe=()=>{let e=h.exag.value;K.children.forEach((t,n)=>{let a=U[n].elevation*e*i+mt;t.scale.set(1,a,1),t.position.set(U[n].x*i,a/2,U[n].z*i)})},d=null,pe,w=new Map,$=new Map,G=0,P=0,ae=0,we=()=>{let e=0,t=0;for(let n of w.values())n.mesh?.visible&&e++,n.failed&&t++;pe?.({drawn:e,loading:G,failed:t})},Ee=e=>{let t=$.get(e);return t||(t=Dt(e,d.spacing*i),$.set(e,t)),t},Te=(e,t)=>{!e.mesh||!e.material||!d||(e.mesh.geometry=Ee(t),e.segments=t,e.material.uniforms.normalStep.value=(d.side-1)/t,e.material.uniforms.gridCell.value=d.spacing/t)},be=e=>{e.mesh&&Z.remove(e.mesh),e.material?.dispose(),e.texture?.dispose(),w.delete(e.key)},ye=()=>{for(let e of[...w.values()])be(e);x.fill(0),u.needsUpdate=!0};function ne(){if(!d)return;let e=c.target,t=v.position.distanceTo(e),n=new Map;if(t<=vt){let a=Math.min(wt,Math.max(pt,t*xt)),r=d.spacing*i,s=d.tiles.map(([o,g])=>({key:`${o}_${g}`,x:o,z:g,ground:Math.hypot(o*r-e.x,g*r-e.z)})).filter(o=>o.ground<=a+r*.71).sort((o,g)=>o.ground-g.ground).slice(0,Et);for(let o of s){let g=Math.hypot(o.x*r-v.position.x,v.position.y,o.z*r-v.position.z),C=O.find(([y])=>g<y)[1];n.set(o.key,C),w.has(o.key)||w.set(o.key,{key:o.key,x:o.x,z:o.z,texture:null,mesh:null,material:null,failed:!1,pending:!1,heights:null,segments:0})}}for(let a of w.values()){let r=n.get(a.key);a.mesh&&(a.mesh.visible=r!==void 0,r!==void 0&&Te(a,r))}if(w.size>et){let a=d.spacing*i,r=o=>Math.hypot(o.x*a-e.x,o.z*a-e.z),s=[...w.values()].filter(o=>!n.has(o.key)&&o.texture).sort((o,g)=>r(g)-r(o));for(let o of s.slice(0,w.size-et))be(o)}for(let a of[...w.values()])!n.has(a.key)&&!a.texture&&!a.failed&&!a.pending&&w.delete(a.key);at(),nt([...n.keys()]),we(),R()}function at(){x.fill(0);for(let e of w.values()){if(!e.mesh?.visible)continue;let t=e.x-b,n=e.z-b;t>=0&&n>=0&&t<p&&n<p&&(x[n*p+t]=255)}u.needsUpdate=!0}function nt(e){let t=d,n=P;for(let a of e){if(G>=Tt)return;let r=w.get(a);r.texture||r.failed||r.pending||(r.pending=!0,G++,t.load(r.x,r.z).then(s=>{n!==P||!w.has(a)||(r.texture=tt(s,t.side),r.heights=s,r.material=new ue({vertexShader:At,fragmentShader:Ct,side:Le,uniforms:{...h,heightTex:{value:r.texture},n:{value:t.side},spacing:{value:t.spacing/(t.side-1)},normalStep:{value:1},gridCell:{value:1}}}),r.mesh=new Y(Ee(O[O.length-1][1]),r.material),Te(r,O[O.length-1][1]),r.mesh.position.set(r.x*t.spacing*i,0,r.z*t.spacing*i),r.mesh.frustumCulled=!1,r.mesh.visible=!1,Z.add(r.mesh))}).catch(()=>{r.failed=!0}).finally(()=>{r.pending=!1,n===P&&(G--,ne())}))}}let Re=()=>{d&&(window.clearTimeout(ae),ae=window.setTimeout(ne,St))},oe=document.createElement("div");oe.className="relief-labels",m.appendChild(oe);let ke=!0,j=[],W=new Oe;function ot(){let e=0,t=v.position.distanceTo(c.target),n=ke?bt.find(([s])=>t<s)[1]:0,a=T.domElement.clientWidth,r=T.domElement.clientHeight;if(n>0)for(let s=0;s<35;s+=n)for(let o=0;o<35;o+=n){let g=-286720+(o+.5)*16384,C=-286720+(s+.5)*16384;if(Math.abs(g)>f||Math.abs(C)>f||(W.set(g*i,ie(g,C)*h.exag.value*i,C*i).project(v),W.z>1||Math.abs(W.x)>1||Math.abs(W.y)>1))continue;let y=j[e]??oe.appendChild(Object.assign(document.createElement("span"),{className:"relief-label"}));j[e++]=y,y.textContent=`${o},${s}`,y.style.transform=`translate(${(W.x+1)/2*a}px, ${(1-W.y)/2*r}px) translate(-50%, -50%)`,y.style.display=""}for(let s=e;s<j.length;s++)j[s].style.display="none"}function ie(e,t){if(d){let n=Math.floor(e/d.spacing+.5),a=Math.floor(t/d.spacing+.5),r=w.get(`${n}_${a}`);if(r?.heights&&r.mesh?.visible&&r.segments>0){let s=d.spacing/(d.side-1),o=(e-(n*d.spacing-d.spacing/2))/s,g=(t-(a*d.spacing-d.spacing/2))/s;return Ze(r.heights,d.side,(d.side-1)/r.segments,E,o,g)}}return F?Je(F,D,f,E,e,t):E}let Se=new Ye,Me=new Ne;function it(e,t){let n=T.domElement.getBoundingClientRect();Me.set((e-n.left)/n.width*2-1,-((t-n.top)/n.height)*2+1),Se.setFromCamera(Me,v);let{origin:a,direction:r}=Se.ray,s=h.exag.value*i,o=y=>a.y+r.y*y-ie((a.x+r.x*y)/i,(a.z+r.z*y)/i)*s,g=0,C=0;for(let y=0;y<yt;y++){let Ce=o(g);if(Ce<=0){let De=C,V=g;for(let ze=0;ze<Rt;ze++){let le=(De+V)/2;o(le)>0?De=le:V=le}let _e=(a.x+r.x*V)/i,We=(a.z+r.z*V)/i;return Math.abs(_e)<=f&&Math.abs(We)<=f?{x:_e,z:We}:null}if(C=g,g+=Math.min(20,Math.max(.01,Ce/Math.max(-r.y,.05)*.5)),r.y>=0&&a.y+r.y*g>60)return null}return null}let He=()=>{let e=m.clientWidth||800,t=m.clientHeight||600;T.setSize(e,t),v.aspect=e/t,v.updateProjectionMatrix(),R()},Ae=new ResizeObserver(He);return Ae.observe(m),He(),c.addEventListener("change",()=>{R(),Re()}),T.setAnimationLoop(()=>{c.update()&&(B=!0),B&&(B=!1,T.render(M,v),ot(),window.clearTimeout(re),re=window.setTimeout(()=>te?.(),kt))}),{setGround(e){let t=f*2/e.pixels;if(e.pixels!==ge){let a=(e.pixels-1)*t*i,r=new Ve(a,a,e.pixels-1,e.pixels-1);r.rotateX(-Math.PI/2),S.geometry.dispose(),S.geometry=r,ge=e.pixels}let n=tt(e.heights,e.pixels);ee?.dispose(),ee=n,A.uniforms.heightTex.value=n,A.uniforms.n.value=e.pixels,A.uniforms.spacing.value=t,h.rasterTex.value=n,h.rasterN.value=e.pixels,F=e.heights,D=e.pixels,ve(),R()},setDrape(e){h.bands.value=e?0:1,_?.dispose(),_=null,e&&(_=new z(e.rgba,e.pixels,e.pixels,Pe),_.magFilter=$e,_.needsUpdate=!0),h.drapeTex.value=_??H,R()},setLines(e){let t=k.getContext("2d");t.clearRect(0,0,Q,Q),t.lineCap=t.lineJoin="round";let n=a=>(a+f)/(f*2)*Q;for(let a of e){t.strokeStyle=a.colour,t.lineWidth=a.width,t.beginPath();for(let r=0;r<a.points.length;r+=2){let s=n(a.points[r]),o=n(a.points[r+1]);r===0?t.moveTo(s,o):t.lineTo(s,o)}t.stroke()}l.needsUpdate=!0,R()},setCrowns(e){U=e,K.clear();for(let t=0;t<e.length;t++)K.add(new Y(fe,he));xe(),R()},setExaggeration(e){h.exag.value=e,xe(),ve(),R()},setWalked(e,t){P++,G=0,ye();for(let n of $.values())n.dispose();if($.clear(),d=e,pe=t,e?.tiles.length){let n=e.tiles.map(([r])=>r),a=e.tiles.map(([,r])=>r);b=Math.min(...n,...a),p=Math.max(...n,...a)-b+1}else b=0,p=1;u.dispose(),x=new Uint8Array(p*p),u=new z(x,p,p,X),u.unpackAlignment=1,u.needsUpdate=!0,h.maskTex.value=u,h.maskLow.value=b,h.maskCount.value=p,h.tileSpacing.value=e?.spacing??1,e?ne():we(),R()},setGridShown(e){h.gridShown.value=e?1:0,ke=e,R()},pick:it,flyTo(e,t,n){let a=ie(e,t)*h.exag.value*i;c.target.set(e*i,a,t*i),v.position.set(e*i-n*.35,a+n*.75,t*i+n*.6),c.update(),R(),Re()},onSettled(e){te=e},setSeamMarked(e){h.seamMarked.value=e?1:0,R()},view(){return{x:c.target.x/i,z:c.target.z/i,km:v.position.distanceTo(c.target)}},dispose(){P++,te=null,window.clearTimeout(re),window.clearTimeout(ae),T.setAnimationLoop(null),Ae.disconnect(),c.dispose(),ye();for(let e of $.values())e.dispose();S.geometry.dispose(),A.dispose(),ee?.dispose(),_?.dispose(),l.dispose(),u.dispose(),H.dispose(),fe.dispose(),he.dispose(),T.dispose(),m.replaceChildren()}}}export{Ft as mountRelief};
