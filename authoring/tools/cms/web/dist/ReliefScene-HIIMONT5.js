import{Ba as X,E as U,F as W,G as B,L as N,Q as I,R as y,Sa as Y,Ta as J,U as w,ca as V,f as S,fa as $,i as G,ia as j,l as _,m as A,n as k,na as K}from"./chunk-5HFMJ6ER.js";var i=1/1e3,Z=1053714,ee=45,b=4096,te=[.17,.33,.38],re=100,ne=5e3,oe=4,ie=16765286,ae=`
  uniform sampler2D heightTex; uniform float n; uniform float exag; uniform float water;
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
  }`,le=`
  uniform sampler2D heightTex; uniform sampler2D drapeTex; uniform sampler2D overlayTex;
  uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius; uniform int bands;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${te.join(", ")});
    float t = clamp(h / ${ne.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${re.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
  }
  void main() {
    float t = 1.0 / n;
    float hl = max(texture2D(heightTex, vTex - vec2(t, 0.0)).r, water), hr = max(texture2D(heightTex, vTex + vec2(t, 0.0)).r, water);
    float hu = max(texture2D(heightTex, vTex - vec2(0.0, t)).r, water), hd = max(texture2D(heightTex, vTex + vec2(0.0, t)).r, water);
    vec3 normal = normalize(vec3(-(hr - hl) * exag / (2.0 * spacing), 1.0, -(hd - hu) * exag / (2.0 * spacing)));
    float light = 0.35 + 0.75 * max(dot(normal, normalize(vec3(-0.6, 0.75, -0.45))), 0.0);
    vec2 world = (vWorld.xz / ${i} + radius) / (2.0 * radius);
    vec3 col = bands == 1 ? heightBands(vHeight) : texture2D(drapeTex, world).rgb;
    vec4 over = texture2D(overlayTex, world);
    gl_FragColor = vec4(mix(col * light, over.rgb, over.a), 1.0);
  }`;function ue(d,u,q,Q){let l=new Y({antialias:!0});l.setPixelRatio(window.devicePixelRatio),d.replaceChildren(l.domElement);let f=new B;f.background=new W(Z);let m=new X(ee,1,.01,5e3),o=new J(m,l.domElement);o.enableDamping=!0,o.maxPolarAngle=Math.PI*.495,o.screenSpacePanning=!1,(e=>{let t=e.x*i,n=e.z*i,r=e.km;o.target.set(t,0,n),m.position.set(t-r*.35,r*.75,n+r*.6),o.update()})(Q??{x:0,z:u*.15,km:u*2.4*i});let v=new w(new Uint8Array([0,0,0,0]),1,1);v.needsUpdate=!0;let h=document.createElement("canvas");h.width=h.height=b;let g=new V(h);g.flipY=!1;let a=new K({vertexShader:ae,fragmentShader:le,uniforms:{heightTex:{value:v},drapeTex:{value:v},overlayTex:{value:g},n:{value:1},spacing:{value:1},exag:{value:6},water:{value:q},radius:{value:u},bands:{value:0}}}),p=new y(new N,a);p.frustumCulled=!1,f.add(p);let E=new U;f.add(E);let C=new $(.4,.4,1,8),D=new I({color:ie}),T=[],H=null,c=null,M=0,R=!0,x=()=>{R=!0},P=()=>{let e=a.uniforms.exag.value;E.children.forEach((t,n)=>{let r=T[n].elevation*e*i+oe;t.scale.set(1,r,1),t.position.set(T[n].x*i,r/2,T[n].z*i)})},z=()=>{let e=d.clientWidth||800,t=d.clientHeight||600;l.setSize(e,t),m.aspect=e/t,m.updateProjectionMatrix(),x()},L=new ResizeObserver(z);return L.observe(d),z(),o.addEventListener("change",x),l.setAnimationLoop(()=>{o.update()&&(R=!0),R&&(R=!1,l.render(f,m))}),{setGround(e){let t=u*2/e.pixels;if(e.pixels!==M){let r=(e.pixels-1)*t*i,s=new j(r,r,e.pixels-1,e.pixels-1);s.rotateX(-Math.PI/2),p.geometry.dispose(),p.geometry=s,M=e.pixels}let n=new w(e.heights,e.pixels,e.pixels,k,_);n.magFilter=n.minFilter=S,n.needsUpdate=!0,H?.dispose(),H=n,a.uniforms.heightTex.value=n,a.uniforms.n.value=e.pixels,a.uniforms.spacing.value=t,x()},setDrape(e){a.uniforms.bands.value=e?0:1,c?.dispose(),c=null,e&&(c=new w(e.rgba,e.pixels,e.pixels,A),c.magFilter=G,c.needsUpdate=!0),a.uniforms.drapeTex.value=c??v,x()},setLines(e){let t=h.getContext("2d");t.clearRect(0,0,b,b),t.lineCap=t.lineJoin="round";let n=r=>(r+u)/(u*2)*b;for(let r of e){t.strokeStyle=r.colour,t.lineWidth=r.width,t.beginPath();for(let s=0;s<r.points.length;s+=2){let F=n(r.points[s]),O=n(r.points[s+1]);s===0?t.moveTo(F,O):t.lineTo(F,O)}t.stroke()}g.needsUpdate=!0,x()},setCrowns(e){T=e,E.clear();for(let t=0;t<e.length;t++)E.add(new y(C,D));P(),x()},setExaggeration(e){a.uniforms.exag.value=e,P(),x()},view(){return{x:o.target.x/i,z:o.target.z/i,km:m.position.distanceTo(o.target)}},dispose(){l.setAnimationLoop(null),L.disconnect(),o.dispose(),p.geometry.dispose(),a.dispose(),H?.dispose(),c?.dispose(),g.dispose(),v.dispose(),C.dispose(),D.dispose(),l.dispose(),d.replaceChildren()}}}export{ue as mountRelief};
