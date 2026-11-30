import{Ba as ke,E as q,F as pe,G as we,J as F,L as Q,Q as Ee,R as $,Sa as Re,Ta as He,U as D,b as fe,ca as Te,f as he,fa as be,i as ve,ia as ye,l as xe,m as ge,n as U,na as Z}from"./chunk-5HFMJ6ER.js";var s=1/1e3,ze=1053714,Fe=45,B=4096,Pe=[.17,.33,.38],Oe=100,Ge=5e3,Ne=4,Ke=16765286,Ue=[.78,.44,.79],$e=6,Be=140,Ie=1.6,Ve=20,je=100,Xe=48,Se=80,Ye=6,P=[[12,512],[25,256],[50,128],[1/0,64]],Je=200,I=`
  uniform sampler2D heightTex; uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius;
  uniform sampler2D maskTex; uniform float maskLow; uniform float maskCount; uniform float tileSpacing;
  float walkedAt(vec2 world) {
    vec2 tile = floor(world / tileSpacing + 0.5) - maskLow;
    if (tile.x < 0.0 || tile.y < 0.0 || tile.x >= maskCount || tile.y >= maskCount) return 0.0;
    return texture2D(maskTex, (tile + 0.5) / maskCount).r;
  }`,Me=`
  uniform sampler2D drapeTex; uniform sampler2D overlayTex; uniform int bands; uniform float normalStep;
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${Pe.join(", ")});
    float t = clamp(h / ${Ge.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${Oe.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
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
    return mix(col * light, over.rgb, over.a);
  }`,qe=`${I}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vTex = vec2(uv.x, 1.0 - uv.y) * (n - 1.0) / n + 0.5 / n;
    float h = texture2D(heightTex, vTex).r;
    vHeight = h;
    vec3 p = position;
    p.y = max(h, water) * exag * ${s};
    vec4 w = modelMatrix * vec4(p, 1.0);
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,Qe=`${I}${Me}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vec2 world = vWorld.xz / ${s};
    if (walkedAt(world) > 0.5) discard;
    gl_FragColor = vec4(shade(vTex, world, vHeight), 1.0);
  }`,Ze=`${I}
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
    vec2 world = w.xz / ${s};
    vSeam = 0.0;
    vSkirt = skirt > 0.5 ? 1.0 : 0.0;
    float y = h;
    if (skirt > 0.5) {
      bool rasterBeside = walkedAt(world + outward * 2.0) < 0.5;
      vec2 span = rasterBeside ? rasterSpan(world, vec2(abs(outward.y), abs(outward.x)), gridCell) : vec2(h);
      float top = max(h, span.y);
      float bottom = min(h, span.x) - ${$e.toFixed(1)};
      y = skirt < 1.5 ? top : bottom;
      vSeam = rasterBeside ? 1.0 : 0.0;
    }
    vHeight = h;
    w.y = y * exag * ${s};
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,et=`${I}${Me}
  uniform float seamMarked;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  void main() {
    vec2 world = vWorld.xz / ${s};
    vec3 col = shade(vTex, world, vHeight);
    if (vSkirt > 0.5) col *= 0.7;
    if (vSeam > 0.5 && seamMarked > 0.5) col = vec3(${Ue.join(", ")});
    gl_FragColor = vec4(col, 1.0);
  }`;function tt(c,f){let p=[],O=[],w=[],R=[],v=[],u=(i,l,d,x,h)=>(p.push((i/c-.5)*f,0,(l/c-.5)*f),O.push(i/c,l/c),w.push(d),R.push(x,h),p.length/3-1);for(let i=0;i<=c;i++)for(let l=0;l<=c;l++)u(l,i,0,0,0);let W=c+1;for(let i=0;i<c;i++)for(let l=0;l<c;l++){let d=i*W+l;v.push(d,d+W,d+1,d+1,d+W,d+W+1)}let H=[[i=>[i,0],0,-1],[i=>[c,i],1,0],[i=>[i,c],0,1],[i=>[0,i],-1,0]];for(let[i,l,d]of H){let x=null;for(let h=0;h<=c;h++){let[m,S]=i(h),b=[u(m,S,1,l,d),u(m,S,2,l,d)];x&&v.push(x[0],x[1],b[0],b[0],x[1],b[1]),x=b}}let E=new Q;return E.setAttribute("position",new F(p,3)),E.setAttribute("tex",new F(O,2)),E.setAttribute("skirt",new F(w,1)),E.setAttribute("outward",new F(R,2)),E.setIndex(v),E}function Ae(c,f){let p=new D(c,f,f,U,xe);return p.magFilter=p.minFilter=he,p.needsUpdate=!0,p}function ot(c,f,p,O){let w=new Re({antialias:!0});w.setPixelRatio(window.devicePixelRatio),c.replaceChildren(w.domElement);let R=new we;R.background=new pe(ze);let v=new ke(Fe,1,.01,5e3),u=new He(v,w.domElement);u.enableDamping=!0,u.maxPolarAngle=Math.PI*.495,u.screenSpacePanning=!1,(e=>{let t=e.x*s,o=e.z*s,a=e.km;u.target.set(t,0,o),v.position.set(t-a*.35,a*.75,o+a*.6),u.update()})(O??{x:0,z:f*.15,km:f*2.4*s});let H=new D(new Uint8Array([0,0,0,0]),1,1);H.needsUpdate=!0;let E=document.createElement("canvas");E.width=E.height=B;let i=new Te(E);i.flipY=!1;let l=new D(new Uint8Array(1),1,1,U);l.needsUpdate=!0;let d=new Uint8Array(1),x=0,h=1,m={drapeTex:{value:H},overlayTex:{value:i},exag:{value:6},water:{value:p},radius:{value:f},bands:{value:0},maskTex:{value:l},maskLow:{value:0},maskCount:{value:1},tileSpacing:{value:1},rasterTex:{value:H},rasterN:{value:1},seamMarked:{value:1}},S=new Z({vertexShader:qe,fragmentShader:Qe,uniforms:{...m,heightTex:{value:H},n:{value:1},spacing:{value:1},normalStep:{value:1}}}),b=new $(new Q,S);b.frustumCulled=!1,R.add(b);let G=new q;R.add(G);let V=new q;R.add(V);let ee=new be(.4,.4,1,8),te=new Ee({color:Ke}),N=[],j=null,C=0,X=null,M=null,re=0,K=!0,y=()=>{K=!0},ae=()=>{if(!j)return;let e=Math.floor((u.target.x/s+f)/(f*2)*C),t=Math.floor((u.target.z/s+f)/(f*2)*C);if(e<0||t<0||e>=C||t>=C)return;let a=Math.max(j[t*C+e],p)*m.exag.value*s-u.target.y;u.target.y+=a,v.position.y+=a,u.update()},oe=()=>{let e=m.exag.value;G.children.forEach((t,o)=>{let a=N[o].elevation*e*s+Ne;t.scale.set(1,a,1),t.position.set(N[o].x*s,a/2,N[o].z*s)})},T=null,ne,g=new Map,_=new Map,L=0,z=0,Y=0,ie=()=>{let e=0,t=0;for(let o of g.values())o.mesh?.visible&&e++,o.failed&&t++;ne?.({drawn:e,loading:L,failed:t})},le=e=>{let t=_.get(e);return t||(t=tt(e,T.spacing*s),_.set(e,t)),t},se=(e,t)=>{!e.mesh||!e.material||!T||(e.mesh.geometry=le(t),e.material.uniforms.normalStep.value=(T.side-1)/t,e.material.uniforms.gridCell.value=T.spacing/t)},ue=e=>{e.mesh&&V.remove(e.mesh),e.material?.dispose(),e.texture?.dispose(),g.delete(e.key)},ce=()=>{for(let e of[...g.values()])ue(e);d.fill(0),l.needsUpdate=!0};function J(){if(!T)return;let e=u.target,t=v.position.distanceTo(e),o=new Map;if(t<=Be){let a=Math.min(je,Math.max(Ve,t*Ie)),r=T.spacing*s,A=T.tiles.map(([n,k])=>({key:`${n}_${k}`,x:n,z:k,ground:Math.hypot(n*r-e.x,k*r-e.z)})).filter(n=>n.ground<=a+r*.71).sort((n,k)=>n.ground-k.ground).slice(0,Xe);for(let n of A){let k=Math.hypot(n.x*r-v.position.x,v.position.y,n.z*r-v.position.z),_e=P.find(([Le])=>k<Le)[1];o.set(n.key,_e),g.has(n.key)||g.set(n.key,{key:n.key,x:n.x,z:n.z,texture:null,mesh:null,material:null,failed:!1,pending:!1})}}for(let a of g.values()){let r=o.get(a.key);a.mesh&&(a.mesh.visible=r!==void 0,r!==void 0&&se(a,r))}if(g.size>Se){let a=T.spacing*s,r=n=>Math.hypot(n.x*a-e.x,n.z*a-e.z),A=[...g.values()].filter(n=>!o.has(n.key)&&n.texture).sort((n,k)=>r(k)-r(n));for(let n of A.slice(0,g.size-Se))ue(n)}for(let a of[...g.values()])!o.has(a.key)&&!a.texture&&!a.failed&&!a.pending&&g.delete(a.key);Ce(),De([...o.keys()]),ie(),y()}function Ce(){d.fill(0);for(let e of g.values()){if(!e.mesh?.visible)continue;let t=e.x-x,o=e.z-x;t>=0&&o>=0&&t<h&&o<h&&(d[o*h+t]=255)}l.needsUpdate=!0}function De(e){let t=T,o=z;for(let a of e){if(L>=Ye)return;let r=g.get(a);r.texture||r.failed||r.pending||(r.pending=!0,L++,t.load(r.x,r.z).then(A=>{o!==z||!g.has(a)||(r.texture=Ae(A,t.side),r.material=new Z({vertexShader:Ze,fragmentShader:et,side:fe,uniforms:{...m,heightTex:{value:r.texture},n:{value:t.side},spacing:{value:t.spacing/(t.side-1)},normalStep:{value:1},gridCell:{value:1}}}),r.mesh=new $(le(P[P.length-1][1]),r.material),se(r,P[P.length-1][1]),r.mesh.position.set(r.x*t.spacing*s,0,r.z*t.spacing*s),r.mesh.frustumCulled=!1,r.mesh.visible=!1,V.add(r.mesh))}).catch(()=>{r.failed=!0}).finally(()=>{r.pending=!1,o===z&&(L--,J())}))}}let We=()=>{T&&(window.clearTimeout(Y),Y=window.setTimeout(J,Je))},de=()=>{let e=c.clientWidth||800,t=c.clientHeight||600;w.setSize(e,t),v.aspect=e/t,v.updateProjectionMatrix(),y()},me=new ResizeObserver(de);return me.observe(c),de(),u.addEventListener("change",()=>{y(),We()}),w.setAnimationLoop(()=>{u.update()&&(K=!0),K&&(K=!1,w.render(R,v))}),{setGround(e){let t=f*2/e.pixels;if(e.pixels!==re){let a=(e.pixels-1)*t*s,r=new ye(a,a,e.pixels-1,e.pixels-1);r.rotateX(-Math.PI/2),b.geometry.dispose(),b.geometry=r,re=e.pixels}let o=Ae(e.heights,e.pixels);X?.dispose(),X=o,S.uniforms.heightTex.value=o,S.uniforms.n.value=e.pixels,S.uniforms.spacing.value=t,m.rasterTex.value=o,m.rasterN.value=e.pixels,j=e.heights,C=e.pixels,ae(),y()},setDrape(e){m.bands.value=e?0:1,M?.dispose(),M=null,e&&(M=new D(e.rgba,e.pixels,e.pixels,ge),M.magFilter=ve,M.needsUpdate=!0),m.drapeTex.value=M??H,y()},setLines(e){let t=E.getContext("2d");t.clearRect(0,0,B,B),t.lineCap=t.lineJoin="round";let o=a=>(a+f)/(f*2)*B;for(let a of e){t.strokeStyle=a.colour,t.lineWidth=a.width,t.beginPath();for(let r=0;r<a.points.length;r+=2){let A=o(a.points[r]),n=o(a.points[r+1]);r===0?t.moveTo(A,n):t.lineTo(A,n)}t.stroke()}i.needsUpdate=!0,y()},setCrowns(e){N=e,G.clear();for(let t=0;t<e.length;t++)G.add(new $(ee,te));oe(),y()},setExaggeration(e){m.exag.value=e,oe(),ae(),y()},setWalked(e,t){z++,L=0,ce();for(let o of _.values())o.dispose();if(_.clear(),T=e,ne=t,e?.tiles.length){let o=e.tiles.map(([r])=>r),a=e.tiles.map(([,r])=>r);x=Math.min(...o,...a),h=Math.max(...o,...a)-x+1}else x=0,h=1;l.dispose(),d=new Uint8Array(h*h),l=new D(d,h,h,U),l.unpackAlignment=1,l.needsUpdate=!0,m.maskTex.value=l,m.maskLow.value=x,m.maskCount.value=h,m.tileSpacing.value=e?.spacing??1,e?J():ie(),y()},setSeamMarked(e){m.seamMarked.value=e?1:0,y()},view(){return{x:u.target.x/s,z:u.target.z/s,km:v.position.distanceTo(u.target)}},dispose(){z++,window.clearTimeout(Y),w.setAnimationLoop(null),me.disconnect(),u.dispose(),ce();for(let e of _.values())e.dispose();b.geometry.dispose(),S.dispose(),X?.dispose(),M?.dispose(),i.dispose(),l.dispose(),H.dispose(),ee.dispose(),te.dispose(),w.dispose(),c.replaceChildren()}}}export{ot as mountRelief};
