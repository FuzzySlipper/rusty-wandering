import{i as Qe}from"./chunk-ASB3WVRY.js";import{Ba as je,E as ue,F as Ne,G as Oe,J as U,L as de,Ma as Ve,Q as Ke,R as Z,Ta as Xe,U as L,Ua as Ye,b as We,ca as Ue,f as ze,fa as Be,i as Fe,ia as Ie,l as Le,m as $e,n as J,na as me,w as Pe,y as Ge}from"./chunk-LYKO5DYB.js";var i=1/1e3,nt=1053714,ot=45,ee=4096,it=[.17,.33,.38],lt=100,st=5e3,ct=4,ut=16765286,dt=[.78,.44,.79],mt=6,ft=140,ht=1.6,xt=20,gt=100,vt=48,qe=80,pt=6,B=[[12,512],[25,256],[50,128],[1/0,64]],wt=[[300,1],[700,5],[1/0,0]],Et=400,Tt=12,bt=200,re=`
  uniform sampler2D heightTex; uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius;
  uniform sampler2D maskTex; uniform float maskLow; uniform float maskCount; uniform float tileSpacing;
  float walkedAt(vec2 world) {
    vec2 tile = floor(world / tileSpacing + 0.5) - maskLow;
    if (tile.x < 0.0 || tile.y < 0.0 || tile.x >= maskCount || tile.y >= maskCount) return 0.0;
    return texture2D(maskTex, (tile + 0.5) / maskCount).r;
  }`,Ze=`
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
    if (h <= water) return vec3(${it.join(", ")});
    float t = clamp(h / ${st.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${lt.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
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
  }`,yt=`${re}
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
  }`,Rt=`${re}${Ze}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vec2 world = vWorld.xz / ${i};
    if (walkedAt(world) > 0.5) discard;
    gl_FragColor = vec4(shade(vTex, world, vHeight), 1.0);
  }`,kt=`${re}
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
      float bottom = min(h, span.x) - ${mt.toFixed(1)};
      y = skirt < 1.5 ? top : bottom;
      vSeam = rasterBeside ? 1.0 : 0.0;
    }
    vHeight = h;
    w.y = y * exag * ${i};
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,St=`${re}${Ze}
  uniform float seamMarked;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  void main() {
    vec2 world = vWorld.xz / ${i};
    vec3 col = shade(vTex, world, vHeight);
    if (vSkirt > 0.5) col *= 0.7;
    if (vSeam > 0.5 && seamMarked > 0.5) col = vec3(${dt.join(", ")});
    gl_FragColor = vec4(col, 1.0);
  }`;function Mt(f,h){let T=[],I=[],b=[],A=[],g=[],u=(l,d,p,y,w)=>(T.push((l/f-.5)*h,0,(d/f-.5)*h),I.push(l/f,d/f),b.push(p),A.push(y,w),T.length/3-1);for(let l=0;l<=f;l++)for(let d=0;d<=f;d++)u(d,l,0,0,0);let $=f+1;for(let l=0;l<f;l++)for(let d=0;d<f;d++){let p=l*$+d;g.push(p,p+$,p+1,p+1,p+$,p+$+1)}let C=[[l=>[l,0],0,-1],[l=>[f,l],1,0],[l=>[l,f],0,1],[l=>[0,l],-1,0]];for(let[l,d,p]of C){let y=null;for(let w=0;w<=f;w++){let[x,D]=l(w),M=[u(x,D,1,d,p),u(x,D,2,d,p)];y&&g.push(y[0],y[1],M[0],M[0],y[1],M[1]),y=M}}let S=new de;return S.setAttribute("position",new U(T,3)),S.setAttribute("tex",new U(I,2)),S.setAttribute("skirt",new U(b,1)),S.setAttribute("outward",new U(A,2)),S.setIndex(g),S}function Je(f,h){let T=new L(f,h,h,J,Le);return T.magFilter=T.minFilter=ze,T.needsUpdate=!0,T}function _t(f,h,T,I){let b=new Xe({antialias:!0});b.setPixelRatio(window.devicePixelRatio),f.replaceChildren(b.domElement);let A=new Oe;A.background=new Ne(nt);let g=new je(ot,1,.01,5e3),u=new Ye(g,b.domElement);u.enableDamping=!0,u.maxPolarAngle=Math.PI*.495,u.screenSpacePanning=!1,(e=>{let t=e.x*i,n=e.z*i,a=e.km;u.target.set(t,0,n),g.position.set(t-a*.35,a*.75,n+a*.6),u.update()})(I??{x:0,z:h*.15,km:h*2.4*i});let C=new L(new Uint8Array([0,0,0,0]),1,1);C.needsUpdate=!0;let S=document.createElement("canvas");S.width=S.height=ee;let l=new Ue(S);l.flipY=!1;let d=new L(new Uint8Array(1),1,1,J);d.needsUpdate=!0;let p=new Uint8Array(1),y=0,w=1,x={drapeTex:{value:C},overlayTex:{value:l},exag:{value:6},water:{value:T},radius:{value:h},bands:{value:0},maskTex:{value:d},maskLow:{value:0},maskCount:{value:1},tileSpacing:{value:1},rasterTex:{value:C},rasterN:{value:1},seamMarked:{value:1},gridShown:{value:1}},D=new me({vertexShader:yt,fragmentShader:Rt,uniforms:{...x,heightTex:{value:C},n:{value:1},spacing:{value:1},normalStep:{value:1}}}),M=new Z(new de,D);M.frustumCulled=!1,A.add(M);let j=new ue;A.add(j);let ae=new ue;A.add(ae);let xe=new Be(.4,.4,1,8),ge=new Ke({color:ut}),V=[],P=null,_=0,ne=null,W=null,ve=0,X=!0,k=()=>{X=!0},pe=()=>{if(!P)return;let e=Math.floor((u.target.x/i+h)/(h*2)*_),t=Math.floor((u.target.z/i+h)/(h*2)*_);if(e<0||t<0||e>=_||t>=_)return;let a=Math.max(P[t*_+e],T)*x.exag.value*i-u.target.y;u.target.y+=a,g.position.y+=a,u.update()},we=()=>{let e=x.exag.value;j.children.forEach((t,n)=>{let a=V[n].elevation*e*i+ct;t.scale.set(1,a,1),t.position.set(V[n].x*i,a/2,V[n].z*i)})},s=null,Ee,E=new Map,G=new Map,N=0,O=0,oe=0,Te=()=>{let e=0,t=0;for(let n of E.values())n.mesh?.visible&&e++,n.failed&&t++;Ee?.({drawn:e,loading:N,failed:t})},be=e=>{let t=G.get(e);return t||(t=Mt(e,s.spacing*i),G.set(e,t)),t},ye=(e,t)=>{!e.mesh||!e.material||!s||(e.mesh.geometry=be(t),e.material.uniforms.normalStep.value=(s.side-1)/t,e.material.uniforms.gridCell.value=s.spacing/t)},Re=e=>{e.mesh&&ae.remove(e.mesh),e.material?.dispose(),e.texture?.dispose(),E.delete(e.key)},ke=()=>{for(let e of[...E.values()])Re(e);p.fill(0),d.needsUpdate=!0};function ie(){if(!s)return;let e=u.target,t=g.position.distanceTo(e),n=new Map;if(t<=ft){let a=Math.min(gt,Math.max(xt,t*ht)),r=s.spacing*i,c=s.tiles.map(([o,m])=>({key:`${o}_${m}`,x:o,z:m,ground:Math.hypot(o*r-e.x,m*r-e.z)})).filter(o=>o.ground<=a+r*.71).sort((o,m)=>o.ground-m.ground).slice(0,vt);for(let o of c){let m=Math.hypot(o.x*r-g.position.x,g.position.y,o.z*r-g.position.z),R=B.find(([v])=>m<v)[1];n.set(o.key,R),E.has(o.key)||E.set(o.key,{key:o.key,x:o.x,z:o.z,texture:null,mesh:null,material:null,failed:!1,pending:!1,heights:null})}}for(let a of E.values()){let r=n.get(a.key);a.mesh&&(a.mesh.visible=r!==void 0,r!==void 0&&ye(a,r))}if(E.size>qe){let a=s.spacing*i,r=o=>Math.hypot(o.x*a-e.x,o.z*a-e.z),c=[...E.values()].filter(o=>!n.has(o.key)&&o.texture).sort((o,m)=>r(m)-r(o));for(let o of c.slice(0,E.size-qe))Re(o)}for(let a of[...E.values()])!n.has(a.key)&&!a.texture&&!a.failed&&!a.pending&&E.delete(a.key);et(),tt([...n.keys()]),Te(),k()}function et(){p.fill(0);for(let e of E.values()){if(!e.mesh?.visible)continue;let t=e.x-y,n=e.z-y;t>=0&&n>=0&&t<w&&n<w&&(p[n*w+t]=255)}d.needsUpdate=!0}function tt(e){let t=s,n=O;for(let a of e){if(N>=pt)return;let r=E.get(a);r.texture||r.failed||r.pending||(r.pending=!0,N++,t.load(r.x,r.z).then(c=>{n!==O||!E.has(a)||(r.texture=Je(c,t.side),r.heights=c,r.material=new me({vertexShader:kt,fragmentShader:St,side:We,uniforms:{...x,heightTex:{value:r.texture},n:{value:t.side},spacing:{value:t.spacing/(t.side-1)},normalStep:{value:1},gridCell:{value:1}}}),r.mesh=new Z(be(B[B.length-1][1]),r.material),ye(r,B[B.length-1][1]),r.mesh.position.set(r.x*t.spacing*i,0,r.z*t.spacing*i),r.mesh.frustumCulled=!1,r.mesh.visible=!1,ae.add(r.mesh))}).catch(()=>{r.failed=!0}).finally(()=>{r.pending=!1,n===O&&(N--,ie())}))}}let Se=()=>{s&&(window.clearTimeout(oe),oe=window.setTimeout(ie,bt))},le=document.createElement("div");le.className="relief-labels",f.appendChild(le);let Me=!0,Y=[],F=new Ge;function rt(){let e=0,t=g.position.distanceTo(u.target),n=Me?wt.find(([c])=>t<c)[1]:0,a=b.domElement.clientWidth,r=b.domElement.clientHeight;if(n>0)for(let c=0;c<35;c+=n)for(let o=0;o<35;o+=n){let m=-286720+(o+.5)*16384,R=-286720+(c+.5)*16384;if(Math.abs(m)>h||Math.abs(R)>h||(F.set(m*i,se(m,R)*x.exag.value*i,R*i).project(g),F.z>1||Math.abs(F.x)>1||Math.abs(F.y)>1))continue;let v=Y[e]??le.appendChild(Object.assign(document.createElement("span"),{className:"relief-label"}));Y[e++]=v,v.textContent=`${o},${c}`,v.style.transform=`translate(${(F.x+1)/2*a}px, ${(1-F.y)/2*r}px) translate(-50%, -50%)`,v.style.display=""}for(let c=e;c<Y.length;c++)Y[c].style.display="none"}function se(e,t){if(s){let n=Math.floor(e/s.spacing+.5),a=Math.floor(t/s.spacing+.5),r=E.get(`${n}_${a}`);if(r?.heights&&r.mesh?.visible){let c=s.spacing/(s.side-1),o=Math.min(Math.max((e-(n*s.spacing-s.spacing/2))/c,0),s.side-1),m=Math.min(Math.max((t-(a*s.spacing-s.spacing/2))/c,0),s.side-1),R=Math.min(Math.floor(o),s.side-2),v=Math.min(Math.floor(m),s.side-2),z=o-R,K=m-v,H=(Q,q)=>Math.max(r.heights[q*s.side+Q],T);return(H(R,v)*(1-z)+H(R+1,v)*z)*(1-K)+(H(R,v+1)*(1-z)+H(R+1,v+1)*z)*K}}return P?Qe(P,_,h,T,e,t):T}let He=new Ve,Ae=new Pe;function at(e,t){let n=b.domElement.getBoundingClientRect();Ae.set((e-n.left)/n.width*2-1,-((t-n.top)/n.height)*2+1),He.setFromCamera(Ae,g);let{origin:a,direction:r}=He.ray,c=x.exag.value*i,o=v=>a.y+r.y*v-se((a.x+r.x*v)/i,(a.z+r.z*v)/i)*c,m=0,R=0;for(let v=0;v<Et;v++){let z=o(m);if(z<=0){let K=R,H=m;for(let _e=0;_e<Tt;_e++){let ce=(K+H)/2;o(ce)>0?K=ce:H=ce}let Q=(a.x+r.x*H)/i,q=(a.z+r.z*H)/i;return Math.abs(Q)<=h&&Math.abs(q)<=h?{x:Q,z:q}:null}if(R=m,m+=Math.min(20,Math.max(.01,z/Math.max(-r.y,.05)*.5)),r.y>=0&&a.y+r.y*m>60)return null}return null}let Ce=()=>{let e=f.clientWidth||800,t=f.clientHeight||600;b.setSize(e,t),g.aspect=e/t,g.updateProjectionMatrix(),k()},De=new ResizeObserver(Ce);return De.observe(f),Ce(),u.addEventListener("change",()=>{k(),Se()}),b.setAnimationLoop(()=>{u.update()&&(X=!0),X&&(X=!1,b.render(A,g),rt())}),{setGround(e){let t=h*2/e.pixels;if(e.pixels!==ve){let a=(e.pixels-1)*t*i,r=new Ie(a,a,e.pixels-1,e.pixels-1);r.rotateX(-Math.PI/2),M.geometry.dispose(),M.geometry=r,ve=e.pixels}let n=Je(e.heights,e.pixels);ne?.dispose(),ne=n,D.uniforms.heightTex.value=n,D.uniforms.n.value=e.pixels,D.uniforms.spacing.value=t,x.rasterTex.value=n,x.rasterN.value=e.pixels,P=e.heights,_=e.pixels,pe(),k()},setDrape(e){x.bands.value=e?0:1,W?.dispose(),W=null,e&&(W=new L(e.rgba,e.pixels,e.pixels,$e),W.magFilter=Fe,W.needsUpdate=!0),x.drapeTex.value=W??C,k()},setLines(e){let t=S.getContext("2d");t.clearRect(0,0,ee,ee),t.lineCap=t.lineJoin="round";let n=a=>(a+h)/(h*2)*ee;for(let a of e){t.strokeStyle=a.colour,t.lineWidth=a.width,t.beginPath();for(let r=0;r<a.points.length;r+=2){let c=n(a.points[r]),o=n(a.points[r+1]);r===0?t.moveTo(c,o):t.lineTo(c,o)}t.stroke()}l.needsUpdate=!0,k()},setCrowns(e){V=e,j.clear();for(let t=0;t<e.length;t++)j.add(new Z(xe,ge));we(),k()},setExaggeration(e){x.exag.value=e,we(),pe(),k()},setWalked(e,t){O++,N=0,ke();for(let n of G.values())n.dispose();if(G.clear(),s=e,Ee=t,e?.tiles.length){let n=e.tiles.map(([r])=>r),a=e.tiles.map(([,r])=>r);y=Math.min(...n,...a),w=Math.max(...n,...a)-y+1}else y=0,w=1;d.dispose(),p=new Uint8Array(w*w),d=new L(p,w,w,J),d.unpackAlignment=1,d.needsUpdate=!0,x.maskTex.value=d,x.maskLow.value=y,x.maskCount.value=w,x.tileSpacing.value=e?.spacing??1,e?ie():Te(),k()},setGridShown(e){x.gridShown.value=e?1:0,Me=e,k()},pick:at,flyTo(e,t,n){let a=se(e,t)*x.exag.value*i;u.target.set(e*i,a,t*i),g.position.set(e*i-n*.35,a+n*.75,t*i+n*.6),u.update(),k(),Se()},setSeamMarked(e){x.seamMarked.value=e?1:0,k()},view(){return{x:u.target.x/i,z:u.target.z/i,km:g.position.distanceTo(u.target)}},dispose(){O++,window.clearTimeout(oe),b.setAnimationLoop(null),De.disconnect(),u.dispose(),ke();for(let e of G.values())e.dispose();M.geometry.dispose(),D.dispose(),ne?.dispose(),W?.dispose(),l.dispose(),d.dispose(),C.dispose(),xe.dispose(),ge.dispose(),b.dispose(),f.replaceChildren()}}}export{_t as mountRelief};
