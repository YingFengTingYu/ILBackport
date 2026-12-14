using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using WindEngine.Graphics.Direct3D9;
using WindEngine.Graphics.Rendering;
using Color = WindEngine.Graphics.Drawing.Color;

sealed class RenderHost : Form, IGraphicsDriverHost
{
    const int W = 320, H = 192;
    public IntPtr WindowHandle => Handle;
    public int BackBufferWidth => ClientSize.Width;
    public int BackBufferHeight => ClientSize.Height;
    public int DisplayWidth => Screen.FromControl(this).Bounds.Width;
    public int DisplayHeight => Screen.FromControl(this).Bounds.Height;
    public bool CanToggleFullScreen => false;
    public bool IsFullScreen => false;
    public bool VerticalSync => false;
    public bool IsRenderThread => !InvokeRequired;
    public void InvokeOnRenderThread(Action action) { if (InvokeRequired) Invoke(action); else action(); }
    public T InvokeOnRenderThread<T>(Func<T> action) => InvokeRequired ? (T)Invoke(action) : action();
    public void SetPreferredWindowSize(int width, int height) => ClientSize = new System.Drawing.Size(width, height);
    public void SetFullScreen(bool full) { if (full) throw new NotSupportedException(); }
    public void ToggleFullScreen() => throw new NotSupportedException();

    static object Field(object owner, string name) => owner.GetType().GetField(name,
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(owner);

    static void Check(int[] frame, int x, int y, int r, int g, int b)
    {
        int abgr = frame[x + W*y];
        Console.WriteLine("({0},{1}) ABGR={2:X8}", x,y,abgr);
        if (Math.Abs((abgr & 255)-r)>1 || Math.Abs(((abgr >> 8)&255)-g)>1 || Math.Abs(((abgr >> 16)&255)-b)>1)
            throw new Exception("Unexpected readback at " + x + "," + y);
    }

    void Draw()
    {
        Console.WriteLine("Creating driver");
        var d = new D3D9GraphicsDriver(this);
        using (var context = new RenderContext(d))
        {
            Console.WriteLine("DeviceType={0} HardwareVertexProcessing={1}", Field(Field(d, "textureCaps"), "DeviceType"), Field(d,"hardwareVertexProcessing"));
            using (var tile = d.CreateImage(4,4))
            using (var target = d.CreateRenderTarget(W,H))
            {
                int[] data = new int[16];
                for (int i = 0; i < 16; i++)
                    data[i] = unchecked((int)(i < 8 ? ((i & 2) == 0 ? 0xff2040e0u : 0xff40d020u) :
                        ((i & 2) == 0 ? 0xffd08040u : 0xff20c0f0u)));
                d.SetImageData(tile, data);
                Console.WriteLine("Uploaded texture 4x4");
                var g = d.Context.CreateGraphics(target);
                d.BeginFrame(0, RenderSortMode.Deferred, RenderRasterizerMode.Default, null);
                g.Clear(new Color(16,32,48));
                g.DrawImage(tile, 16,16,160,160);
                g.Color = new Color(16,64,224,128);
                g.FillRect(48,48,240,96);
                d.EndFrame();
                g.PrepareForReuse();
                var screen = d.Context.CreateGraphics();
                d.BeginFrame(0, RenderSortMode.Deferred, RenderRasterizerMode.Default, null);
                screen.Clear(Color.Black);
                screen.DrawImage(target,0,0);
                d.EndFrame();
                d.Present();
                Console.WriteLine("Presented");
                screen.PrepareForReuse();
                int[] frame = new int[W*H];
                d.GetImageData(target,frame);
                File.WriteAllBytes("abgr.bin", ToBytes(frame));
                using (var bmp = new System.Drawing.Bitmap(W,H))
                {
                    for (int y=0; y<H; y++)
                    for (int x=0; x<W; x++)
                    {
                        int p=frame[x+y*W];
                        bmp.SetPixel(x,y,System.Drawing.Color.FromArgb(p&255,(p>>8)&255,(p>>16)&255));
                    }
                    bmp.Save("readback.png", System.Drawing.Imaging.ImageFormat.Png);
                }
                Check(frame, 4,4, 16,32,48);
                Check(frame, 32,32, 224,64,32);
                Check(frame, 152,32, 32,208,64);
                Check(frame, 32,156, 64,128,208);
                Check(frame, 152,156, 240,192,32);
                Check(frame, 60,60, 120,64,128);
                Check(frame, 220,100, 16,48,136);
            }
        }
    }
    static byte[] ToBytes(int[] pixels)
    {
        var bytes=new byte[pixels.Length*4];
        Buffer.BlockCopy(pixels,0,bytes,0,bytes.Length);
        return bytes;
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("CLR {0} {1} bit",Environment.Version,IntPtr.Size*8);
            if (Environment.Version.Major != int.Parse(args[0]) || IntPtr.Size*8 != int.Parse(args[1])) return 2;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            using (var host=new RenderHost { Text="WindEngine Direct3D9", ShowInTaskbar=false, ClientSize=new System.Drawing.Size(W,H) })
            {
                host.Shown += delegate { host.Draw(); host.Close(); };
                Application.Run(host);
            }
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var name=a.GetName().Name;
                if (name.StartsWith("SharpDX")) throw new Exception(name);
                if (name.StartsWith("WindEngine") || name.StartsWith("ILBackport") || name=="Legacy")
                    Console.WriteLine("{0} {1} {2}",name,a.ImageRuntimeVersion,a.Location);
            }
            return 0;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
}
