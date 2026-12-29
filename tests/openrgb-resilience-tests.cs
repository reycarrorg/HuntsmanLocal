using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Text;
using System.Diagnostics;
using RazerLocal;

// Offline transport tests. No OpenRGB executable or hardware; every listener
// binds an OS-assigned port, never the installed server's port 6743.
class OpenRgbResilienceTests
{
    static int passed;
    static byte[] fixture;
    static void Assert(bool condition,string name) { if(!condition) throw new Exception(name); passed++; }
    static void String(BinaryWriter w,string text) { byte[] b=Encoding.UTF8.GetBytes(text+"\0"); w.Write((ushort)b.Length); w.Write(b); }
    static byte[] Fixture(bool hardware=false)
    {
        // Synthetic protocol 3 layout, following RGBController.cpp's serializer.
        using(MemoryStream m=new MemoryStream()) using(BinaryWriter w=new BinaryWriter(m))
        {
            w.Write(0U); w.Write(5U);
            String(w,"Razer Huntsman Tournament Edition"); String(w,"Razer"); String(w,"Test fixture"); String(w,"1.0"); String(w,"test"); String(w,"HID: vid_1532&pid_0243");
            w.Write((ushort)(hardware ? 3 : 1)); w.Write(hardware ? 1U : 0U); String(w,"Direct");
            uint[] mode={0,48,0,0,0,255,0,0,0,255,0,1}; foreach(uint x in mode) w.Write(x);
            w.Write((ushort)0);
            if(hardware) {
                String(w,"Wave");
                foreach(uint v in new uint[]{5,18,0,0,0,255,0,0,0,255,1,0}) w.Write(v);
                w.Write((ushort)0);
                String(w,"Breathing");
                foreach(uint v in new uint[]{3,208,0,0,0,255,1,2,0,255,0,3}) w.Write(v);
                w.Write((ushort)1); w.Write(0U);
            }
            w.Write((ushort)1); String(w,"Keyboard");
            w.Write(2U); w.Write(108U); w.Write(108U); w.Write(108U); w.Write((ushort)440); w.Write(6U); w.Write(18U);
            // Model the 108-slot TE layout with 87 keys. Gaps stay dark.
            int[] holes={0,2,18,36,54,67,69,70,71,72,74,85,87,89,90,94,95,96,98,99,100};
            for(int i=0;i<108;i++) w.Write(Array.IndexOf(holes,i)<0 ? i : -1);
            w.Write((ushort)108); for(int i=0;i<108;i++) { String(w,"Key "+i); w.Write((uint)i); }
            w.Write((ushort)108); for(int i=0;i<108;i++) w.Write(0U);
            w.Flush(); m.Position=0; w.Write((uint)m.Length); return m.ToArray();
        }
    }
    static byte[] Read(Stream s,int size) { byte[] b=new byte[size]; int n=0; while(n<size) { int k=s.Read(b,n,size-n); if(k==0) throw new EndOfStreamException(); n+=k; } return b; }
    static void Reply(Stream s,uint device,uint kind,byte[] data)
    {
        using(MemoryStream m=new MemoryStream()) using(BinaryWriter w=new BinaryWriter(m))
        { w.Write(new byte[]{79,82,71,66}); w.Write(device); w.Write(kind); w.Write((uint)data.Length); w.Write(data); byte[] b=m.ToArray(); s.Write(b,0,b.Length); }
    }
    static void Scenario(string behavior)
    {
        TcpListener listener=new TcpListener(IPAddress.Loopback,0); listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port; Assert(port!=6743,"isolated port");
        bool sequence=behavior=="from wave" || behavior=="already direct";
        var packets=new System.Collections.Generic.List<byte[]>();
        Exception workerError=null; int mutations=0; ManualResetEvent queued=new ManualResetEvent(false);
        Thread worker=new Thread(delegate()
        {
            try
            {
                using(TcpClient accepted=listener.AcceptTcpClient()) using(NetworkStream s=accepted.GetStream())
                {
                    s.ReadTimeout=6000; int counts=0;
                    while(true)
                    {
                        byte[] h;
                        try { h=Read(s,16); } catch(EndOfStreamException) { break; }
                        uint device=BitConverter.ToUInt32(h,4),kind=BitConverter.ToUInt32(h,8); byte[] body=Read(s,(int)BitConverter.ToUInt32(h,12));
                        if(kind==40) Reply(s,device,kind,BitConverter.GetBytes(3U));
                        else if(kind==50) { }
                        else if(kind==1)
                        {
                            byte[] description=behavior=="from wave" ? Fixture(true) : (byte[])fixture.Clone();
                            if(behavior=="wrong identity") description[12]=(byte)'X';
                            if(behavior=="bad length") description[0]=0;
                            Reply(s,device,kind,description);
                            if(behavior=="queued change") { Reply(s,0,100,new byte[0]); queued.Set(); }
                        }
                        else if(kind==0)
                        {
                            counts++;
                            if(counts>1 && behavior=="disconnect") break;
                            if(counts>1 && behavior=="trickle timeout")
                            {
                                for(int b=0;b<12;b++) { s.WriteByte((byte)'O'); Thread.Sleep(450); }
                                break;
                            }
                            if(counts>1 && behavior=="oversized") { byte[] header=new byte[]{79,82,71,66,0,0,0,0,0,0,0,0,1,0,16,0}; s.Write(header,0,header.Length); continue; }
                            if(counts>1 && behavior=="notification") { Reply(s,0,100,new byte[0]); continue; }
                            Reply(s,device,kind,BitConverter.GetBytes(counts>1 && behavior=="count changed" ? 2U : 1U));
                        }
                        else if(kind==1050 || kind==1101) { mutations++; packets.Add(body); }
                    }
                }
            }
            catch(Exception ex) { if(!(ex is IOException) && !(ex is SocketException)) workerError=ex; }
        });
        worker.IsBackground=true; worker.Start();
        TcpClient tcp=new TcpClient(); tcp.Connect(IPAddress.Loopback,port); OpenRgbLighting lighting=null;
        try
        {
            if(behavior=="wrong identity" || behavior=="bad length")
            {
                bool failed=false; try { lighting=new OpenRgbLighting(tcp); } catch(IOException) { failed=true; }
                Assert(failed,"reject "+behavior);
            }
            else
            {
                lighting=new OpenRgbLighting(tcp); Assert(lighting.IsConnected,"connected "+behavior);
                byte[][] pixels=new byte[6][]; for(int row=0;row<6;row++) pixels[row]=new byte[54];
                if(sequence) {
                    pixels[0][0]=255; // Unmapped
                    pixels[0][3]=12; pixels[0][4]=34; pixels[0][5]=56; // Escape
                    pixels[5][51]=99; // Right arrow
                    lighting.StageBrightness(114);
                    lighting.WriteFrame(pixels);
                    lighting.WriteFrame(pixels);
                    lighting.SetBrightness(0);
                    lighting.SetBrightness(114);
                    if(behavior=="from wave") {
                        lighting.StageBrightness(83);
                        lighting.ApplyEffect("Breathing",1,2,3,4,5,6,1,false);
                    }
                }
                else if(behavior=="happy")
                {
                    lighting.VerifyConnection(); lighting.WriteFrame(pixels); Assert(lighting.IsConnected,"healthy after frame");
                }
                else
                {
                    if(behavior=="queued change") {
                        Assert(queued.WaitOne(1000),"notification queued");
                        // A completed server write does not mean the 16-byte header has arrived.
                        Assert(SpinWait.SpinUntil(delegate { return tcp.Available>=16; },1500),
                            "client received complete notification");
                    }
                    Stopwatch duration=Stopwatch.StartNew();
                    bool failed=false; try { if(behavior=="queued change") lighting.WriteFrame(pixels); else lighting.VerifyConnection(); } catch(IOException) { failed=true; }
                    if(behavior=="trickle timeout") Assert(duration.ElapsedMilliseconds<5200,"total timeout bounds trickle response");
                    Assert(failed,"fail "+behavior); Assert(!lighting.IsConnected,"invalidate "+behavior);
                    failed=false; try { lighting.WriteFrame(pixels); } catch(IOException) { failed=true; }
                    Assert(failed,"block replay "+behavior);
                }
            }
        }
        finally
        {
            if(lighting!=null) { lighting.Dispose(); lighting.Dispose(); Assert(!lighting.IsConnected,"disposed"); }
            tcp.Close(); listener.Stop(); Assert(worker.Join(2000),"worker ended"); queued.Dispose();
        }
        if(workerError!=null) throw workerError;
        if(sequence) {
            Assert(mutations==(behavior=="from wave" ? 6 : 5),"one mode change, two frames, dim/restore, optional preset");
            ModePacket(packets[0],0,"Direct",114,1);
            foreach(int i in new[]{1,2}) {
                byte[] b=packets[i];
                Assert(b.Length==438 && BitConverter.ToUInt32(b,0)==438 && BitConverter.ToUInt16(b,4)==108,"108-slot packet");
                Assert(BitConverter.ToUInt32(b,6)==0 && BitConverter.ToUInt32(b,10)==0x0038220c && BitConverter.ToUInt32(b,434)==99,"RGB packing and gaps");
            }
            ModePacket(packets[3],0,"Direct",0,1);
            ModePacket(packets[4],0,"Direct",114,1);
            if(behavior=="from wave") {
                ModePacket(packets[5],2,"Breathing",83,2);
                byte[] b=packets[5];
                Assert(BitConverter.ToUInt32(b,b.Length-8)==0x030201 && BitConverter.ToUInt32(b,b.Length-4)==0x060504,"two chosen colors");
            }
            return;
        }
        Assert(mutations==(behavior=="happy" ? 1 : 0),"no writes after fault "+behavior);
    }
    static void ModePacket(byte[] b,int index,string name,uint brightness,uint colorMode)
    {
        int start=10+BitConverter.ToUInt16(b,8);
        Assert(BitConverter.ToInt32(b,0)==b.Length && BitConverter.ToInt32(b,4)==index &&
            Encoding.UTF8.GetString(b,10,start-11)==name,"mode packet "+name);
        Assert(BitConverter.ToUInt32(b,start+36)==brightness && BitConverter.ToUInt32(b,start+44)==colorMode,"brightness and color mode");
    }
    static void ConfigTests()
    {
        string path=Path.GetTempFileName();
        try
        {
            string good="{\"Detectors\":{\"detectors\":{\"Razer Huntsman Tournament Edition\":true,\"Other\":false}},\"Server\":{\"all_controllers\":false,\"default_host\":\"127.0.0.1\",\"default_port\":6743}}";
            File.WriteAllText(path,good); OpenRgbLighting.ValidateConfiguration(path); passed++;
            foreach(string bad in new string[]{good.Replace("\"Other\":false","\"Other\":true"),good.Replace("127.0.0.1","0.0.0.0"),good.Replace("6743","6744"),good.Replace("Edition\":true","Edition\":false"),"{}","garbage"})
            { File.WriteAllText(path,bad); bool failed=false; try { OpenRgbLighting.ValidateConfiguration(path); } catch(IOException) { failed=true; } Assert(failed,"reject invalid config"); }
        }
        finally { File.Delete(path); }
    }
    static int Main()
    {
        try
        {
            fixture=Fixture(); ConfigTests();
            foreach(string scenario in new string[]{"happy","from wave","already direct","disconnect","notification","count changed","oversized","queued change","wrong identity","bad length","trickle timeout"}) Scenario(scenario);
            Console.WriteLine("PASS: "+passed+" assertions; ephemeral mock TCP only, no keyboard or OpenRGB process."); return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
