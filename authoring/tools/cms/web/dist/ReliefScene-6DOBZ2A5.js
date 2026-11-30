import{Ba as ye,E as q,F as he,G as ge,J as F,L as Q,Q as Ee,R as K,Sa as ke,Ta as Re,U as W,b as me,ca as Te,f as fe,fa as we,i as xe,ia as be,l as ve,m as pe,n as G,na as Z}from"./chunk-5HFMJ6ER.js";var l=1/1e3,Le=1053714,ze=45,U=4096,Fe=[.17,.33,.38],Oe=100,Pe=5e3,Ne=4,Be=16765286,Ge=[.78,.44,.79],Ke=6,Ue=140,$e=1.6,Ie=20,Ve=100,je=48,He=80,Xe=6,ee=[[12,512],[25,256],[50,128],[1/0,64]],Ye=200,$=`
  uniform sampler2D heightTex; uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius;
  uniform sampler2D maskTex; uniform float maskLow; uniform float maskCount; uniform float tileSpacing;
  float walkedAt(vec2 world) {
    vec2 tile = floor(world / tileSpacing + 0.5) - maskLow;
    if (tile.x < 0.0 || tile.y < 0.0 || tile.x >= maskCount || tile.y >= maskCount) return 0.0;
    return texture2D(maskTex, (tile + 0.5) / maskCount).r;
  }`,Me=`
  uniform sampler2D drapeTex; uniform sampler2D overlayTex; uniform int bands; uniform float normalStep;
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${Fe.join(", ")});
    float t = clamp(h / ${Pe.toFixed(1)}, 0.0, 1.0);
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
  }`,Je=`${$}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vTex = vec2(uv.x, 1.0 - uv.y) * (n - 1.0) / n + 0.5 / n;
    float h = texture2D(heightTex, vTex).r;
    vHeight = h;
    vec3 p = position;
    p.y = max(h, water) * exag * ${l};
    vec4 w = modelMatrix * vec4(p, 1.0);
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,qe=`${$}${Me}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vec2 world = vWorld.xz / ${l};
    if (walkedAt(world) > 0.5) discard;
    gl_FragColor = vec4(shade(vTex, world, vHeight), 1.0);
  }`,Qe=`${$}
  uniform sampler2D rasterTex; uniform float rasterN;
  attribute vec2 tex; attribute float skirt; attribute vec2 outward;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  float rasterAt(vec2 world) {
    vec2 at = (world + radius) / (2.0 * radius) * rasterN - 0.5;
    vec2 base = floor(at), f = at - base;
    float h00 = texture2D(rasterTex, (base + 0.5) / rasterN).r, h10 = texture2D(rasterTex, (base + vec2(1.5, 0.5)) / rasterN).r;
    float h01 = texture2D(rasterTex, (base + vec2(0.5, 1.5)) / rasterN).r, h11 = texture2D(rasterTex, (base + 1.5) / rasterN).r;
    return mix(mix(h00, h10, f.x), mix(h01, h11, f.x), f.y);
  }
  void main() {
    vTex = tex * (n - 1.0) / n + 0.5 / n;
    float h = max(texture2D(heightTex, vTex).r, water);
    vec4 w = modelMatrix * vec4(position, 1.0);
    vec2 world = w.xz / ${l};
    vSeam = 0.0;
    vSkirt = skirt > 0.5 ? 1.0 : 0.0;
    float y = h;
    if (skirt > 0.5) {
      bool rasterBeside = walkedAt(world + outward * 2.0) < 0.5;
      float r = max(rasterAt(world), water);
      float top = rasterBeside ? max(h, r) : h;
      float bottom = (rasterBeside ? min(h, r) : h) - ${Ke.toFixed(1)};
      y = skirt < 1.5 ? top : bottom;
      vSeam = rasterBeside ? 1.0 : 0.0;
    }
    vHeight = h;
    w.y = y * exag * ${l};
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`,Ze=`${$}${Me}
  uniform float seamMarked;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  void main() {
    vec2 world = vWorld.xz / ${l};
    vec3 col = shade(vTex, world, vHeight);
    if (vSkirt > 0.5) col *= 0.7;
    if (vSeam > 0.5 && seamMarked > 0.5) col = vec3(${Ge.join(", ")});
    gl_FragColor = vec4(col, 1.0);
  }`;function et(c,f){let g=[],O=[],E=[],R=[],v=[],u=(i,s,d,p,x)=>(g.push((i/c-.5)*f,0,(s/c-.5)*f),O.push(i/c,s/c),E.push(d),R.push(p,x),g.length/3-1);for(let i=0;i<=c;i++)for(let s=0;s<=c;s++)u(s,i,0,0,0);let C=c+1;for(let i=0;i<c;i++)for(let s=0;s<c;s++){let d=i*C+s;v.push(d,d+C,d+1,d+1,d+C,d+C+1)}let H=[[i=>[i,0],0,-1],[i=>[c,i],1,0],[i=>[i,c],0,1],[i=>[0,i],-1,0]];for(let[i,s,d]of H){let p=null;for(let x=0;x<=c;x++){let[m,S]=i(x),w=[u(m,S,1,s,d),u(m,S,2,s,d)];p&&v.push(p[0],p[1],w[0],w[0],p[1],w[1]),p=w}}let T=new Q;return T.setAttribute("position",new F(g,3)),T.setAttribute("tex",new F(O,2)),T.setAttribute("skirt",new F(E,1)),T.setAttribute("outward",new F(R,2)),T.setIndex(v),T}function Se(c,f){let g=new W(c,f,f,G,ve);return g.magFilter=g.minFilter=fe,g.needsUpdate=!0,g}function at(c,f,g,O){let E=new ke({antialias:!0});E.setPixelRatio(window.devicePixelRatio),c.replaceChildren(E.domElement);let R=new ge;R.background=new he(Le);let v=new ye(ze,1,.01,5e3),u=new Re(v,E.domElement);u.enableDamping=!0,u.maxPolarAngle=Math.PI*.495,u.screenSpacePanning=!1,(e=>{let t=e.x*l,o=e.z*l,a=e.km;u.target.set(t,0,o),v.position.set(t-a*.35,a*.75,o+a*.6),u.update()})(O??{x:0,z:f*.15,km:f*2.4*l});let H=new W(new Uint8Array([0,0,0,0]),1,1);H.needsUpdate=!0;let T=document.createElement("canvas");T.width=T.height=U;let i=new Te(T);i.flipY=!1;let s=new W(new Uint8Array(1),1,1,G);s.needsUpdate=!0;let d=new Uint8Array(1),p=0,x=1,m={drapeTex:{value:H},overlayTex:{value:i},exag:{value:6},water:{value:g},radius:{value:f},bands:{value:0},maskTex:{value:s},maskLow:{value:0},maskCount:{value:1},tileSpacing:{value:1},rasterTex:{value:H},rasterN:{value:1},seamMarked:{value:1}},S=new Z({vertexShader:Je,fragmentShader:qe,uniforms:{...m,heightTex:{value:H},n:{value:1},spacing:{value:1},normalStep:{value:1}}}),w=new K(new Q,S);w.frustumCulled=!1,R.add(w);let P=new q;R.add(P);let I=new q;R.add(I);let te=new we(.4,.4,1,8),re=new Ee({color:Be}),N=[],V=null,D=0,j=null,A=null,ae=0,B=!0,b=()=>{B=!0},oe=()=>{if(!V)return;let e=Math.floor((u.target.x/l+f)/(f*2)*D),t=Math.floor((u.target.z/l+f)/(f*2)*D);if(e<0||t<0||e>=D||t>=D)return;let a=Math.max(V[t*D+e],g)*m.exag.value*l-u.target.y;u.target.y+=a,v.position.y+=a,u.update()},ne=()=>{let e=m.exag.value;P.children.forEach((t,o)=>{let a=N[o].elevation*e*l+Ne;t.scale.set(1,a,1),t.position.set(N[o].x*l,a/2,N[o].z*l)})},y=null,ie,h=new Map,_=new Map,L=0,z=0,X=0,se=()=>{let e=0,t=0;for(let o of h.values())o.mesh?.visible&&e++,o.failed&&t++;ie?.({drawn:e,loading:L,failed:t})},Y=e=>{let t=_.get(e);return t||(t=et(e,y.spacing*l),_.set(e,t)),t},le=e=>{e.mesh&&I.remove(e.mesh),e.material?.dispose(),e.texture?.dispose(),h.delete(e.key)},ue=()=>{for(let e of[...h.values()])le(e);d.fill(0),s.needsUpdate=!0};function J(){if(!y)return;let e=u.target,t=v.position.distanceTo(e),o=new Map;if(t<=Ue){let a=Math.min(Ve,Math.max(Ie,t*$e)),r=y.spacing*l,M=y.tiles.map(([n,k])=>({key:`${n}_${k}`,x:n,z:k,ground:Math.hypot(n*r-e.x,k*r-e.z)})).filter(n=>n.ground<=a+r*.71).sort((n,k)=>n.ground-k.ground).slice(0,je);for(let n of M){let k=Math.hypot(n.x*r-v.position.x,v.position.y,n.z*r-v.position.z),Ce=ee.find(([_e])=>k<_e)[1];o.set(n.key,Ce),h.has(n.key)||h.set(n.key,{key:n.key,x:n.x,z:n.z,texture:null,mesh:null,material:null,failed:!1,pending:!1})}}for(let a of h.values()){let r=o.get(a.key);a.mesh&&(a.mesh.visible=r!==void 0,r!==void 0&&a.mesh.geometry!==Y(r)&&(a.mesh.geometry=Y(r),a.material.uniforms.normalStep.value=(y.side-1)/r))}if(h.size>He){let a=y.spacing*l,r=n=>Math.hypot(n.x*a-e.x,n.z*a-e.z),M=[...h.values()].filter(n=>!o.has(n.key)&&n.texture).sort((n,k)=>r(k)-r(n));for(let n of M.slice(0,h.size-He))le(n)}for(let a of[...h.values()])!o.has(a.key)&&!a.texture&&!a.failed&&!a.pending&&h.delete(a.key);Ae(),De([...o.keys()]),se(),b()}function Ae(){d.fill(0);for(let e of h.values()){if(!e.mesh?.visible)continue;let t=e.x-p,o=e.z-p;t>=0&&o>=0&&t<x&&o<x&&(d[o*x+t]=255)}s.needsUpdate=!0}function De(e){let t=y,o=z;for(let a of e){if(L>=Xe)return;let r=h.get(a);r.texture||r.failed||r.pending||(r.pending=!0,L++,t.load(r.x,r.z).then(M=>{o!==z||!h.has(a)||(r.texture=Se(M,t.side),r.material=new Z({vertexShader:Qe,fragmentShader:Ze,side:me,uniforms:{...m,heightTex:{value:r.texture},n:{value:t.side},spacing:{value:t.spacing/(t.side-1)},normalStep:{value:1}}}),r.mesh=new K(Y(ee[ee.length-1][1]),r.material),r.mesh.position.set(r.x*t.spacing*l,0,r.z*t.spacing*l),r.mesh.frustumCulled=!1,r.mesh.visible=!1,I.add(r.mesh))}).catch(()=>{r.failed=!0}).finally(()=>{r.pending=!1,o===z&&(L--,J())}))}}let We=()=>{y&&(window.clearTimeout(X),X=window.setTimeout(J,Ye))},ce=()=>{let e=c.clientWidth||800,t=c.clientHeight||600;E.setSize(e,t),v.aspect=e/t,v.updateProjectionMatrix(),b()},de=new ResizeObserver(ce);return de.observe(c),ce(),u.addEventListener("change",()=>{b(),We()}),E.setAnimationLoop(()=>{u.update()&&(B=!0),B&&(B=!1,E.render(R,v))}),{setGround(e){let t=f*2/e.pixels;if(e.pixels!==ae){let a=(e.pixels-1)*t*l,r=new be(a,a,e.pixels-1,e.pixels-1);r.rotateX(-Math.PI/2),w.geometry.dispose(),w.geometry=r,ae=e.pixels}let o=Se(e.heights,e.pixels);j?.dispose(),j=o,S.uniforms.heightTex.value=o,S.uniforms.n.value=e.pixels,S.uniforms.spacing.value=t,m.rasterTex.value=o,m.rasterN.value=e.pixels,V=e.heights,D=e.pixels,oe(),b()},setDrape(e){m.bands.value=e?0:1,A?.dispose(),A=null,e&&(A=new W(e.rgba,e.pixels,e.pixels,pe),A.magFilter=xe,A.needsUpdate=!0),m.drapeTex.value=A??H,b()},setLines(e){let t=T.getContext("2d");t.clearRect(0,0,U,U),t.lineCap=t.lineJoin="round";let o=a=>(a+f)/(f*2)*U;for(let a of e){t.strokeStyle=a.colour,t.lineWidth=a.width,t.beginPath();for(let r=0;r<a.points.length;r+=2){let M=o(a.points[r]),n=o(a.points[r+1]);r===0?t.moveTo(M,n):t.lineTo(M,n)}t.stroke()}i.needsUpdate=!0,b()},setCrowns(e){N=e,P.clear();for(let t=0;t<e.length;t++)P.add(new K(te,re));ne(),b()},setExaggeration(e){m.exag.value=e,ne(),oe(),b()},setWalked(e,t){z++,L=0,ue();for(let o of _.values())o.dispose();if(_.clear(),y=e,ie=t,e?.tiles.length){let o=e.tiles.map(([r])=>r),a=e.tiles.map(([,r])=>r);p=Math.min(...o,...a),x=Math.max(...o,...a)-p+1}else p=0,x=1;s.dispose(),d=new Uint8Array(x*x),s=new W(d,x,x,G),s.unpackAlignment=1,s.needsUpdate=!0,m.maskTex.value=s,m.maskLow.value=p,m.maskCount.value=x,m.tileSpacing.value=e?.spacing??1,e?J():se(),b()},setSeamMarked(e){m.seamMarked.value=e?1:0,b()},view(){return{x:u.target.x/l,z:u.target.z/l,km:v.position.distanceTo(u.target)}},dispose(){z++,window.clearTimeout(X),E.setAnimationLoop(null),de.disconnect(),u.dispose(),ue();for(let e of _.values())e.dispose();w.geometry.dispose(),S.dispose(),j?.dispose(),A?.dispose(),i.dispose(),s.dispose(),H.dispose(),te.dispose(),re.dispose(),E.dispose(),c.replaceChildren()}}}export{at as mountRelief};
