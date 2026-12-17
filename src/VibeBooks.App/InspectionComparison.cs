using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace VibeBooks.App;

public sealed partial class ShelfBook
{
    // Export the same jacket, page block and spine as the WPF inspector.
    internal string InspectionScene()
    {
        var meshes = Shape((int)Math.Round(halfDepth * 1000));
        var materials = volume.Children.OfType<System.Windows.Media.Media3D.GeometryModel3D>().ToArray();
        var parts = new List<object>();
        foreach (var mesh in meshes)
        {
            if (mesh.Positions.Count == 0) continue;
            var model = materials.First(m => ReferenceEquals(m.Geometry, mesh));
            var group = (System.Windows.Media.Media3D.MaterialGroup)model.Material;
            var brush = group.Children.OfType<System.Windows.Media.Media3D.DiffuseMaterial>().First().Brush;
            int part = Array.IndexOf(meshes, mesh);
            var (w,h) = part switch { 2 => (1080,1500), 3 => (1440,240), 1 => (16,256), _ => (4,4) };
            double[]? frame = null;
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(brush,null,new Rect(0,0,w,h));
                if (part == 2 && Cover == null)
                {
                    double left = (Hinge + 45) * w / 720d;
                    var c = ((SolidColorBrush)cloth).Color;
                    // Store the frame in jacket coordinates. Its pixel coverage is
                    // computed after projection, independently of texture mip levels.
                    frame = [left / w, 675 / 720d, .045, c.R*.3+c.G*.6+c.B*.1 > 139 ? 0 : 1];
                }
            }
            var bmp = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            bmp.Render(drawing);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = new MemoryStream();
            png.Save(stream);
            var vertices = new List<float>();
            for (int i=0; i<mesh.Positions.Count; i++)
            {
                var p=mesh.Positions[i]; var n=mesh.Normals[i]; var uv=mesh.TextureCoordinates[i];
                vertices.AddRange(new float[]{(float)p.X,(float)p.Y,(float)p.Z,(float)n.X,(float)n.Y,(float)n.Z,(float)uv.X,(float)uv.Y});
            }
            parts.Add(new { vertices, frame, image=Convert.ToBase64String(stream.ToArray()) });
        }
        return JsonSerializer.Serialize(parts);
    }
}

public partial class MainWindow
{
    private WebView2? inspectionView;
    private Task<CoreWebView2Environment>? inspectionEnvironment;
    private bool inspectionActive;

    private void ReleaseInspection()
    {
        if (inspectionView is not { } view) return;
        inspectionView = null;
        inspectionActive = false;
        ShelfZoomLayer.Children.Remove(view);
        view.Dispose();
        if (shelfZoom != null) shelfZoom.Opacity = 1;
        if (!zoomClosing && ShelfZoomLayer.IsVisible) ShelfZoomLayer.Focus();
    }

    private async void StartInspection()
    {
        if (!useGpuShelf || zoomVolume is not { } volume || shelfZoom is not { } zoom || zoomClosing || inspectionView != null) return;
        WebView2? view = null;
        bool Current() => view != null && inspectionView == view && shelfZoom == zoom && !zoomClosing;
        void Fallback(string reason)
        {
            System.Diagnostics.Trace.WriteLine(reason);
            if (Current()) Dispatcher.InvokeAsync(() => { if (Current()) ReleaseInspection(); });
        }
        try
        {
            view = new WebView2
            {
                Width = ShelfZoomLayer.ActualWidth, Height = ShelfZoomLayer.ActualHeight,
                DefaultBackgroundColor = System.Drawing.Color.Transparent,
                Visibility = Visibility.Hidden, Focusable = true
            };
            inspectionView = view;
            ShelfZoomLayer.Children.Add(view);
            if (inspectionEnvironment == null || inspectionEnvironment.IsFaulted)
                inspectionEnvironment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "VibeBooks-Renderer"),
                    new CoreWebView2EnvironmentOptions("--use-angle=d3d11"));
            var env = await inspectionEnvironment;
            if (!Current()) return;
            await view.EnsureCoreWebView2Async(env);
            if (!Current()) return;
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.ProcessFailed += (_, args) => Fallback(args.ProcessFailedKind.ToString());
            core.WebMessageReceived += (_, msg) =>
            {
                if (!Current()) return;
                try
                {
                    switch (msg.TryGetWebMessageAsString())
                    {
                        case "ready":
                            core.PostWebMessageAsJson(volume.InspectionScene());
                            break;
                        case "drawn":
                            if (orbitPress.HasValue || orbitAngles.HasValue || inspectionScale != 1) { Fallback("WPF interaction started"); return; }
                            var pose = volume.Orientation;
                            core.PostWebMessageAsJson(JsonSerializer.Serialize(new {
                                x = zoomTarget.X + zoomTarget.Width / 2, y = zoomTarget.Y + zoomTarget.Height / 2,
                                height = zoomTarget.Height, yaw = pose.X, pitch = pose.Y,
                                motion = SystemParameters.ClientAreaAnimation
                            }));
                            inspectionActive = true;
                            view.Visibility = Visibility.Visible;
                            view.Focus();
                            break;
                        case "visible":
                            zoom.Opacity = 0;
                            break;
                        case "close":
                            Dispatcher.InvokeAsync(() => { if (Current()) CloseShelfZoom(); });
                            break;
                        default: Fallback(msg.TryGetWebMessageAsString()); break;
                    }
                }
                catch (Exception ex) { Fallback(ex.Message); }
            };
            core.NavigateToString(InspectionPage);
            await Task.Delay(8000);
            if (Current() && zoom.Opacity != 0) Fallback("Inspection startup timeout");
        }
        catch (Exception ex) { Fallback(ex.Message); }
    }
    const string InspectionPage = """
<!doctype html><meta charset=utf-8><style>html,body{margin:0;overflow:hidden;background:transparent}canvas{position:absolute;display:block;touch-action:none}</style>
<canvas></canvas>
<script>
const send=s=>chrome.webview.postMessage(s), canvas=document.querySelector('canvas');
function fail(e){send('error: '+String(e))}
window.onerror=msg=>fail(msg);window.onunhandledrejection=e=>fail(e.reason);
canvas.onwebglcontextlost=()=>fail('context lost');
onkeydown=e=>{if(e.key==='Escape')send('close')};
const gl=canvas.getContext('webgl2',{antialias:true,alpha:true,depth:true});
if(!gl)throw Error('WebGL 2 недоступен');
const aniso=gl.getExtension('EXT_texture_filter_anisotropic');
const af=aniso?Math.min(16,gl.getParameter(aniso.MAX_TEXTURE_MAX_ANISOTROPY_EXT)):1;
const program=gl.createProgram();
function shader(type,src){const s=gl.createShader(type);gl.shaderSource(s,src);gl.compileShader(s);if(!gl.getShaderParameter(s,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(s));gl.attachShader(program,s)}
shader(gl.VERTEX_SHADER,`#version 300 es
layout(location=0) in vec3 position;layout(location=1) in vec3 normal;layout(location=2) in vec2 tex;
uniform vec4 pose;uniform vec2 center;out vec2 uv;out vec3 n;
void main(){float a=pose.x,b=pose.y;mat3 r=mat3(1,0,0,0,cos(b),sin(b),0,-sin(b),cos(b))*mat3(cos(a),0,-sin(a),0,1,0,sin(a),0,cos(a));
vec3 p=r*position;uv=tex;n=r*normal;gl_Position=vec4(p.x*pose.z*pose.w,p.y*pose.z,-p.z*.25,1.-p.z/12.);gl_Position.xy+=center*gl_Position.w;}`);
shader(gl.FRAGMENT_SHADER,`#version 300 es
precision highp float;in vec2 uv;in vec3 n;uniform sampler2D tex;out vec4 color;
uniform vec4 rule;
// Integrate the projected stroke across a pixel, even at grazing angles.
float coverage(float d, float halfWidth, float footprint){
    float r=max(footprint*.58, .000001);
    return clamp((min(d+r,halfWidth)-max(d-r,-halfWidth))/(2.*r),0.,1.);
}
void main(){
    float light=.76+.24*max(0.,dot(normalize(n),normalize(vec3(-.35,.5,1.))));
    vec3 rgb=texture(tex,uv).rgb;
    if(rule.y>0.){
        vec2 pixel=fwidth(uv);
        vec2 d=min(uv-vec2(rule.x,rule.z),vec2(rule.y,1.-rule.z)-uv);
        float vertical=coverage(d.x,.003/.72,pixel.x)*smoothstep(-pixel.y,.0,d.y+.003);
        float horizontal=coverage(d.y,.003,pixel.y)*smoothstep(-pixel.x,.0,d.x+.003/.72);
        vec3 foil=vec3(.961,.871,.702)*rule.w;
        rgb=mix(rgb,foil,max(vertical,horizontal));
    }
    color=vec4(rgb*light,1.);
}`);
gl.linkProgram(program);if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));
gl.useProgram(program);gl.enable(gl.DEPTH_TEST);gl.clearColor(0,0,0,0);
const rule=gl.getUniformLocation(program,'rule');
const pose=gl.getUniformLocation(program,'pose'),parts=[];let yaw=.25,pitch=.12,scale=.81;
function draw(){gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);gl.uniform4f(pose,yaw,pitch,scale,canvas.height/canvas.width);for(const p of parts){gl.uniform4fv(rule,p.frame);gl.bindTexture(gl.TEXTURE_2D,p.texture);gl.bindVertexArray(p.vao);gl.drawArrays(gl.TRIANGLES,0,p.count)}}
// Keep sample positions stable during movement. Limit the extra work on
// large displays, and submit at most one frame per refresh interval.
const center=gl.getUniformLocation(program,'center');
let base,down=null,vx=0,vy=0,goal=1,zoom=1,last=0,pending=false;
function invalidate(){if(!pending){pending=true;requestAnimationFrame(frame)}}
function frame(now){
    pending=false;
    if(!base)return;
    const dt=Math.min(.04,Math.max(0,(now-last)/1000));last=now;
    if(!down){yaw+=vx*dt;pitch+=vy*dt;vx*=Math.exp(-6*dt);vy*=Math.exp(-6*dt)}
    zoom+= (goal-zoom)*(base.motion?1-Math.exp(-dt*18):1);
    if(Math.abs(goal-zoom)<.001)zoom=goal;
    scale=base.height*zoom/(1.11*surfaceHeight);
    const half=Math.min(innerHeight/2,base.height*zoom*.5);
    const side=Math.min(innerWidth/2,base.height*zoom*.37);
    const x=Math.min(innerWidth-side,Math.max(side,base.x));
    const y=Math.min(innerHeight-half,Math.max(half,base.y));
    // Snap the canvas, not the model, to physical pixels. Keep the subpixel
    // remainder in the projection so diagonal edges move continuously.
    const dpr=devicePixelRatio;
    const left=Math.round((x-surfaceWidth/2)*dpr)/dpr;
    const top=Math.round((y-surfaceHeight/2)*dpr)/dpr;
    canvas.style.left=left+'px';canvas.style.top=top+'px';
    gl.uniform2f(center,2*(x-left)/surfaceWidth-1,1-2*(y-top)/surfaceHeight);
    draw();
    if(zoom!==goal||(!down&&Math.hypot(vx,vy)>.01))invalidate();
}
// Restrict supersampling to the book, not the transparent library behind it.
// The mesh fits a radius of 1.27 with the camera at z=12. Reserve enough
// room for the entire orbit so changing angle never reallocates the buffer.
let surfaceWidth=1,surfaceHeight=1;
const maxSide=Math.min(gl.getParameter(gl.MAX_RENDERBUFFER_SIZE),gl.getParameter(gl.MAX_TEXTURE_SIZE));
function resize(){
    if(!base)return;
    const dpr=devicePixelRatio;
    const extent=Math.ceil(base.height*1.8*1.18*dpr)+4;
    const w=Math.min(extent,Math.ceil(innerWidth*dpr)+2);
    const h=Math.min(extent,Math.ceil(innerHeight*dpr)+2);
    surfaceWidth=w/dpr;surfaceHeight=h/dpr;
    canvas.style.width=surfaceWidth+'px';canvas.style.height=surfaceHeight+'px';
    // Prefer exact 2:1 or 3:1 reduction instead of a fractional resampling grid.
    const budget=Math.min(3,Math.sqrt(5600000/(w*h)),maxSide/Math.max(w,h));
    const factor=budget>=2?Math.floor(budget):Math.min(maxSide/Math.max(w,h),Math.max(1,budget));
    canvas.width=Math.round(w*factor);canvas.height=Math.round(h*factor);
    gl.viewport(0,0,canvas.width,canvas.height);invalidate();
}
onresize=resize;
window.addEventListener('pointerdown',e=>{if(base && e.target!==canvas && e.button===0)send('close')});
canvas.onpointerdown=e=>{
    if(!base||e.button!==0)return;
    const pixel=new Uint8Array(4);
        const bounds=canvas.getBoundingClientRect();
    draw();gl.readPixels(Math.floor((e.clientX-bounds.left)*canvas.width/bounds.width),canvas.height-1-Math.floor((e.clientY-bounds.top)*canvas.height/bounds.height),1,1,gl.RGBA,gl.UNSIGNED_BYTE,pixel);
    if(pixel[3]===0){send('close');return}
    vx=vy=0;down=e;canvas.setPointerCapture(e.pointerId);canvas.style.cursor='grabbing';
};
canvas.onpointermove=e=>{
    if(!down||down.pointerId!==e.pointerId)return;
    const dt=Math.max(8,e.timeStamp-down.timeStamp);
    const dx=(e.clientX-down.clientX)*.011,dy=(e.clientY-down.clientY)*.011;
    yaw+=dx;pitch+=dy;vx=.6*vx+.4*dx*1000/dt;vy=.6*vy+.4*dy*1000/dt;
    down=e;invalidate();
};
canvas.onlostpointercapture=e=>{
    if(!down)return;
    if(!base.motion||e.timeStamp-down.timeStamp>75)vx=vy=0;
    const k=Math.max(1,Math.hypot(vx,vy)/7);vx/=k;vy/=k;
    down=null;canvas.style.cursor='default';invalidate();
};
window.onwheel=e=>{e.preventDefault();goal=Math.max(.65,Math.min(1.8,goal*Math.exp(-e.deltaY*.001)));invalidate()};
canvas.ondblclick=()=>{vx=vy=0;yaw=base.yaw*Math.PI/180;pitch=base.pitch*Math.PI/180;goal=1;invalidate()};
chrome.webview.addEventListener('message',async e=>{
if(!Array.isArray(e.data)){
    base=e.data;yaw=base.yaw*Math.PI/180;pitch=base.pitch*Math.PI/180;resize();
    requestAnimationFrame(()=>{if(gl.getError())fail('render');else send('visible')});return;
}
for(const part of e.data){const img=new Image();img.src='data:image/png;base64,'+part.image;await img.decode();
const texture=gl.createTexture();gl.bindTexture(gl.TEXTURE_2D,texture);gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,img);
gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE);
gl.generateMipmap(gl.TEXTURE_2D);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR_MIPMAP_LINEAR);if(aniso)gl.texParameterf(gl.TEXTURE_2D,aniso.TEXTURE_MAX_ANISOTROPY_EXT,af);
const vao=gl.createVertexArray();gl.bindVertexArray(vao);gl.bindBuffer(gl.ARRAY_BUFFER,gl.createBuffer());gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(part.vertices),gl.STATIC_DRAW);
for(let i=0;i<3;i++){gl.enableVertexAttribArray(i);gl.vertexAttribPointer(i,i===2?2:3,gl.FLOAT,false,32,i*12)}parts.push({vao,texture,frame:part.frame??[0,0,0,0],count:part.vertices.length/8})}
if(gl.getError())throw Error('WebGL');send('drawn')});send('ready');
</script>
""";
}
