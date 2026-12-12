using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RazerLocal
{
    // OpenRGB SDK v3 wire format, from the GPL-2.0-or-later OpenRGB sources
    // cited in the project notices. A count reply fences request handling, not visible light.
    public sealed class OpenRgbLighting : IDisposable
    {
        private const int Port=6743;
        private static readonly object ownerGate=new object();
        private static Process ownedServer;
        private static int clients;
        private readonly object gate=new object();
        private TcpClient client;
        private NetworkStream stream;
        private bool disposed,registered;
        private string connectionError;
        private uint expectedControllerCount;
        private Stopwatch requestClock;
        private const int RequestTimeout=4000;
        private uint deviceIndex,activeMode;
        private int ledCount,brightness=255;
        private bool brightnessPending;
        private uint[] matrix;
        private readonly List<Mode> modes=new List<Mode>();
        public string BackendName { get { return "OpenRGB 1.0 / local SDK"; } }
        public bool IsConnected { get { lock(gate) { return !disposed && connectionError==null && stream!=null && client!=null && client.Connected; } } }

        public void VerifyConnection()
        {
            lock(gate) { CheckOpen(); Fence(); }
        }

        private sealed class Mode
        {
            internal string Name;
            internal uint[] Values;
            internal uint[] Colors;
        }

        public OpenRgbLighting()
        {
            try
            {
                lock(ownerGate)
                {
                    EnsureServer(); clients++; registered=true;
                }
                client=new TcpClient();
                IAsyncResult connect=client.BeginConnect(IPAddress.Loopback,Port,null,null);
                using(connect.AsyncWaitHandle) { if(!connect.AsyncWaitHandle.WaitOne(3000)) throw new IOException("OpenRGB connection timed out."); }
                client.EndConnect(connect); client.NoDelay=true;
                stream=client.GetStream(); stream.ReadTimeout=4000; stream.WriteTimeout=4000;
                InitializeController();
            }
            catch { Dispose(); throw; }
        }

        // Test seam: accepted ephemeral loopback sockets only; never starts a controller.
        internal OpenRgbLighting(TcpClient connectedClient)
        {
            try
            {
                client=connectedClient; client.NoDelay=true;
                stream=client.GetStream(); stream.ReadTimeout=RequestTimeout; stream.WriteTimeout=RequestTimeout;
                InitializeController();
            }
            catch { Dispose(); throw; }
        }

        private void InitializeController()
        {
                byte[] protocol=Request(0,40,BitConverter.GetBytes((uint)3));
                if(protocol.Length!=4 || BitConverter.ToUInt32(protocol,0)<3) throw new IOException("OpenRGB SDK protocol 3 is required.");
                Send(0,50,Encoding.UTF8.GetBytes("Huntsman Local\0"));
                uint count=ControllerCount();
                if(count>128) throw new IOException("Unexpected OpenRGB controller count.");
                expectedControllerCount=count;
                int matches=0;
                for(uint index=0;index<count;index++)
                {
                    byte[] description=Request(index,1,BitConverter.GetBytes((uint)3));
                    using(BinaryReader reader=Reader(description))
                    {
                        if(reader.ReadUInt32()!=description.Length) throw new IOException("Invalid controller description length.");
                        reader.ReadUInt32();
                        string name=ReadString(reader); ReadString(reader); ReadString(reader); ReadString(reader); ReadString(reader);
                        string location=ReadString(reader);
                        if(!String.Equals(name,"Razer Huntsman Tournament Edition",StringComparison.Ordinal) ||
                           location.IndexOf("vid_1532&pid_0243",StringComparison.OrdinalIgnoreCase)<0) continue;
                        if(++matches!=1) throw new IOException("More than one matching Huntsman TE is connected; select one explicitly before lighting.");
                        deviceIndex=index; ParseTarget(reader);
                    }
                }
                if(matches!=1) throw new IOException("OpenRGB did not expose the exact Huntsman Tournament Edition (1532:0243).");
        }

        private void ParseTarget(BinaryReader reader)
        {
            int modeCount=reader.ReadUInt16(); activeMode=reader.ReadUInt32();
            if(modeCount<1 || modeCount>64 || activeMode>=modeCount) throw new IOException("Invalid OpenRGB mode table.");
            for(int i=0;i<modeCount;i++)
            {
                Mode mode=new Mode { Name=ReadString(reader),Values=new uint[12] };
                for(int j=0;j<12;j++) mode.Values[j]=reader.ReadUInt32();
                int colors=reader.ReadUInt16(); if(colors>108) throw new IOException("Invalid mode color count.");
                mode.Colors=new uint[colors]; for(int j=0;j<colors;j++) mode.Colors[j]=reader.ReadUInt32(); modes.Add(mode);
            }
            uint[] foundMatrix=null;
            int zoneCount=reader.ReadUInt16(); if(zoneCount<1 || zoneCount>8) throw new IOException("Invalid OpenRGB zone table.");
            for(int i=0;i<zoneCount;i++)
            {
                ReadString(reader); reader.ReadUInt32(); reader.ReadUInt32(); reader.ReadUInt32(); reader.ReadUInt32();
                int length=reader.ReadUInt16(); long end=reader.BaseStream.Position+length;
                if(end>reader.BaseStream.Length) throw new IOException("Truncated matrix map.");
                if(length!=0)
                {
                    if(length<8) throw new IOException("Truncated matrix dimensions.");
                    uint height=reader.ReadUInt32(),width=reader.ReadUInt32();
                    if(height==6 && width==18 && length==440)
                    {
                        if(foundMatrix!=null) throw new IOException("Ambiguous keyboard matrix.");
                        foundMatrix=new uint[108]; for(int j=0;j<108;j++) foundMatrix[j]=reader.ReadUInt32();
                    }
                }
                reader.BaseStream.Position=end;
            }
            ledCount=reader.ReadUInt16();
            if((ledCount!=87 && ledCount!=108) || foundMatrix==null) throw new IOException("Unexpected Huntsman TE layout; refusing guessed LED mapping.");
            matrix=foundMatrix;
            HashSet<uint> mapped=new HashSet<uint>();
            foreach(uint index in matrix) if(index!=UInt32.MaxValue)
            {
                if(index>=ledCount || !mapped.Add(index)) throw new IOException("Matrix references an invalid or duplicate LED.");
            }
            if(mapped.Count!=87) throw new IOException("Incomplete Huntsman TE matrix; expected 87 physical keys.");
            for(int i=0;i<ledCount;i++) { ReadString(reader); reader.ReadUInt32(); }
            int count=reader.ReadUInt16(); if(count!=ledCount) throw new IOException("LED color count mismatch.");
            for(int i=0;i<count;i++) reader.ReadUInt32();
            if(reader.BaseStream.Position!=reader.BaseStream.Length) throw new IOException("Unexpected protocol 3 description fields.");
            Mode active=modes[(int)activeMode];
            if(active.Values[5]!=active.Values[4]) brightness=FromRange(active.Values[9],active.Values[4],active.Values[5]);
        }

        // During an effect change, applying brightness to the OLD active mode
        // would replay that effect before selecting the new one. Stage the level
        // and include it in the next mode packet, even if Direct was the default.
        internal void StageBrightness(int value)
        {
            if(value<0 || value>255) throw new ArgumentOutOfRangeException("value");
            lock(gate)
            {
                CheckOpen();
                brightness=value;
                brightnessPending=true;
            }
        }

        public void SetBrightness(int value)
        {
            if(value<0 || value>255) throw new ArgumentOutOfRangeException("value");
            lock(gate)
            {
                CheckOpen(); brightness=value; Mode mode=Copy(modes[(int)activeMode]);
                mode.Values[9]=ToRange(value,mode.Values[4],mode.Values[5]);
                UpdateMode((int)activeMode,mode); Fence();
            }
        }

        public void ApplyEffect(string effect,byte red,byte green,byte blue,byte red2,byte green2,byte blue2,int speed,bool reverse)
        {
            lock(gate)
            {
                CheckOpen(); string name=effect=="Spectrum" ? "Spectrum Cycle" : effect=="Custom" || effect=="Imported" ? "Direct" : effect;
                int index=FindMode(name); Mode mode=Copy(modes[index]);
                mode.Values[9]=ToRange(brightness,mode.Values[4],mode.Values[5]);
                if(mode.Values[2]!=mode.Values[3]) mode.Values[8]=ToRange(Math.Max(0,Math.Min(255,(speed-1)*85)),mode.Values[2],mode.Values[3]);
                if(name=="Wave") mode.Values[10]=reverse ? 0U : 1U;
                if(name=="Static" || name=="Reactive" || name=="Breathing" || name=="Starlight")
                {
                    int colors=(name=="Breathing" || name=="Starlight") ? 2 : 1;
                    colors=Math.Max((int)mode.Values[6],Math.Min(colors,(int)mode.Values[7]));
                    if(colors<1 || colors>2) throw new IOException("Unsupported advertised effect color count.");
                    // A server can advertise Breathing with random colors selected.
                    // Request the chosen palette explicitly (MODE_COLORS_MODE_SPECIFIC).
                    mode.Values[11]=2;
                    mode.Colors=colors==1 ? new uint[] {Color(red,green,blue)} : new uint[] {Color(red,green,blue),Color(red2,green2,blue2)};
                }
                UpdateMode(index,mode); Fence();
            }
        }

        public void WriteFrame(byte[][] pixels)
        {
            if(pixels==null || pixels.Length!=6) throw new ArgumentException("A frame needs six rows.");
            for(int row=0;row<6;row++) if(pixels[row]==null || pixels[row].Length!=54) throw new ArgumentException("Each frame row needs eighteen RGB colors.");
            lock(gate)
            {
                CheckOpen(); int direct=FindMode("Direct");
                if(brightnessPending || activeMode!=(uint)direct)
                {
                    Mode mode=Copy(modes[direct]); mode.Values[9]=ToRange(brightness,mode.Values[4],mode.Values[5]); UpdateMode(direct,mode);
                }
                uint[] colors=new uint[ledCount];
                for(int row=0;row<6;row++) for(int col=0;col<18;col++)
                {
                    uint target=matrix[row*18+col]; if(target==UInt32.MaxValue) continue;
                    colors[target]=Color(pixels[row][col*3],pixels[row][col*3+1],pixels[row][col*3+2]);
                }
                using(MemoryStream buffer=new MemoryStream()) using(BinaryWriter writer=new BinaryWriter(buffer))
                {
                    writer.Write((uint)(6+4*ledCount)); writer.Write((ushort)ledCount);
                    foreach(uint color in colors) writer.Write(color); Send(deviceIndex,1050,buffer.ToArray());
                }
                Fence();
            }
        }

        private void UpdateMode(int index,Mode mode)
        {
            using(MemoryStream buffer=new MemoryStream()) using(BinaryWriter writer=new BinaryWriter(buffer))
            {
                writer.Write((uint)0); writer.Write(index); WriteString(writer,mode.Name);
                foreach(uint value in mode.Values) writer.Write(value);
                writer.Write((ushort)mode.Colors.Length); foreach(uint color in mode.Colors) writer.Write(color);
                writer.Flush(); uint length=(uint)buffer.Length; buffer.Position=0; writer.Write(length); writer.Flush();
                Send(deviceIndex,1101,buffer.ToArray());
            }
            activeMode=(uint)index; modes[index]=mode; brightnessPending=false;
        }
        private int FindMode(string name)
        {
            for(int i=0;i<modes.Count;i++) if(String.Equals(modes[i].Name,name,StringComparison.OrdinalIgnoreCase)) return i;
            throw new NotSupportedException("The OpenRGB backend does not advertise "+name+" for this keyboard. Choose an available effect or Imported/Custom.");
        }
        private static Mode Copy(Mode mode) { return new Mode {Name=mode.Name,Values=(uint[])mode.Values.Clone(),Colors=(uint[])mode.Colors.Clone()}; }
        private static uint Color(byte red,byte green,byte blue) { return (uint)(red | (green<<8) | (blue<<16)); }
        private static uint ToRange(int value,uint min,uint max) { return (uint)Math.Round(min+((double)max-min)*value/255.0); }
        private static int FromRange(uint value,uint min,uint max) { return Math.Max(0,Math.Min(255,(int)Math.Round(((double)value-min)*255.0/((double)max-min)))); }
        private void Fence()
        {
            if(ControllerCount()!=expectedControllerCount) FailConnection("OpenRGB device list changed. Reconnect before applying lighting.");
        }
        private uint ControllerCount() { byte[] data=Request(0,0,new byte[0]); if(data.Length!=4) FailConnection("Invalid controller-count reply."); return BitConverter.ToUInt32(data,0); }
        private void Send(uint device,uint packet,byte[] data)
        {
            try
            {
            using(MemoryStream buffer=new MemoryStream()) using(BinaryWriter writer=new BinaryWriter(buffer))
            {
                writer.Write(new byte[] {79,82,71,66}); writer.Write(device); writer.Write(packet); writer.Write((uint)data.Length); writer.Write(data);
                byte[] message=buffer.ToArray(); stream.Write(message,0,message.Length);
            }
            }
            catch(Exception ex) { if(ex is IOException || ex is SocketException || ex is ObjectDisposedException) Invalidate(ex.Message); throw; }
        }
        private byte[] Request(uint device,uint packet,byte[] data)
        {
            requestClock=Stopwatch.StartNew();
            try
            {
            Send(device,packet,data);
            for(int ignored=0;ignored<64;ignored++)
            {
                byte[] header=ReadExact(16);
                if(header[0]!=79 || header[1]!=82 || header[2]!=71 || header[3]!=66) throw new IOException("Invalid OpenRGB response header.");
                uint replyDevice=BitConverter.ToUInt32(header,4),reply=BitConverter.ToUInt32(header,8),length=BitConverter.ToUInt32(header,12);
                if(length>1048576) throw new IOException("Oversized OpenRGB response.");
                byte[] result=ReadExact((int)length);
                if(reply==100) throw new IOException("OpenRGB device list changed. Reconnect before applying lighting.");
                if(reply==packet && replyDevice==device) return result;
            }
            throw new IOException("OpenRGB did not return the requested reply.");
            }
            catch(Exception ex) { if(ex is IOException || ex is SocketException || ex is ObjectDisposedException) Invalidate(ex.Message); throw; }
            finally { requestClock=null; }
        }
        private byte[] ReadExact(int count)
        {
            byte[] bytes=new byte[count]; int offset=0;
            while(offset<count)
            {
                long remaining=RequestTimeout-(requestClock==null ? 0 : requestClock.ElapsedMilliseconds);
                if(remaining<=0) throw new IOException("OpenRGB response timed out.");
                stream.ReadTimeout=(int)remaining;
                int got=stream.Read(bytes,offset,count-offset); if(got==0) throw new IOException("OpenRGB disconnected."); offset+=got;
            }
            return bytes;
        }
        private static BinaryReader Reader(byte[] data) { return new BinaryReader(new MemoryStream(data,false),Encoding.UTF8); }
        private static string ReadString(BinaryReader reader)
        {
            int length=reader.ReadUInt16(); if(length<1 || length>8192 || length>reader.BaseStream.Length-reader.BaseStream.Position) throw new IOException("Invalid SDK string length.");
            byte[] bytes=reader.ReadBytes(length); if(bytes[length-1]!=0) throw new IOException("Unterminated SDK string.");
            return new UTF8Encoding(false,true).GetString(bytes,0,length-1);
        }
        private static void WriteString(BinaryWriter writer,string text) { byte[] bytes=Encoding.UTF8.GetBytes(text+"\0"); writer.Write((ushort)bytes.Length); writer.Write(bytes); }
        private void CheckOpen()
        {
            if(disposed) throw new ObjectDisposedException("OpenRgbLighting");
            if(connectionError!=null) throw new IOException("OpenRGB connection needs recovery: "+connectionError);
            // No requests are outstanding here. A queued list-change packet must be
            // consumed before the next write can use an obsolete controller index.
            if(stream.DataAvailable)
            {
                requestClock=Stopwatch.StartNew();
                try
                {
                    byte[] header=ReadExact(16);
                    uint packet=BitConverter.ToUInt32(header,8);
                    FailConnection(packet==100 ? "OpenRGB device list changed. Reconnect before applying lighting." : "Unexpected queued OpenRGB response; reconnect before applying lighting.");
                }
                catch(IOException ex) { Invalidate(ex.Message); throw; }
                finally { requestClock=null; }
            }
        }
        private void FailConnection(string message) { Invalidate(message); throw new IOException(message); }
        private void Invalidate(string message)
        {
            connectionError=message;
            try { if(client!=null) client.Close(); } catch(SocketException) { }
        }

        internal static void ValidateConfiguration(string path)
        {
            FileInfo file=new FileInfo(path);
            if(!file.Exists || file.Length>1048576) throw new IOException("The isolated OpenRGB configuration is missing or oversized.");
            try
            {
                Dictionary<string,object> config=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
                Dictionary<string,object> detectors=(Dictionary<string,object>)((Dictionary<string,object>)config["Detectors"])["detectors"];
                bool target=false;
                foreach(KeyValuePair<string,object> entry in detectors)
                {
                    if(!(entry.Value is bool)) throw new IOException("Invalid OpenRGB detector setting.");
                    if(entry.Key=="Razer Huntsman Tournament Edition") target=(bool)entry.Value;
                    else if((bool)entry.Value) throw new IOException("Only the Huntsman Tournament Edition detector may be enabled.");
                }
                Dictionary<string,object> server=(Dictionary<string,object>)config["Server"];
                if(!target || !(server["all_controllers"] is bool) || (bool)server["all_controllers"] ||
                    !Object.Equals(server["default_host"],"127.0.0.1") || Convert.ToInt32(server["default_port"])!=Port)
                    throw new IOException("OpenRGB must use the exact keyboard detector and its isolated loopback server.");
            }
            catch(Exception ex)
            {
                if(ex is IOException) throw;
                if(ex is ArgumentException || ex is InvalidCastException || ex is KeyNotFoundException || ex is FormatException || ex is OverflowException || ex is NullReferenceException)
                    throw new IOException("The isolated OpenRGB configuration is invalid. Reinstall Huntsman Local.",ex);
                throw;
            }
        }

        private static void EnsureServer()
        {
            string root=AppDomain.CurrentDomain.BaseDirectory,exe=Path.Combine(root,@"OpenRGB\OpenRGB.exe"),config=Path.Combine(root,@"OpenRGB\config");
            if(!File.Exists(exe) || !File.Exists(Path.Combine(config,"OpenRGB.json"))) throw new FileNotFoundException("Lighting component missing. Build with -WithLighting to enable Apply.");
            ValidateConfiguration(Path.Combine(config,"OpenRGB.json"));
            int pid=ListenerPid(); if(pid!=0) { VerifyServer(pid); return; }
            if(ownedServer!=null)
            {
                if(!ownedServer.HasExited) throw new IOException("The owned OpenRGB server is still starting or is unavailable. Wait and reconnect.");
                ownedServer.Dispose(); ownedServer=null;
            }
            ownedServer=Process.Start(new ProcessStartInfo(exe,"--server --server-host 127.0.0.1 --server-port 6743 --config \""+config+"\"") {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)});
            Stopwatch wait=Stopwatch.StartNew();
            while(wait.ElapsedMilliseconds<15000)
            {
                if(ownedServer.HasExited) throw new IOException("The isolated OpenRGB server exited during startup.");
                pid=ListenerPid(); if(pid!=0) { VerifyServer(pid); if(pid!=ownedServer.Id) throw new IOException("Another process took the OpenRGB port."); return; }
                Thread.Sleep(150);
            }
            throw new IOException("The isolated OpenRGB server did not become ready.");
        }
        private static void VerifyServer(int pid)
        {
            using(Process process=Process.GetProcessById(pid))
            {
                string actual=Path.GetFullPath(process.MainModule.FileName),root=AppDomain.CurrentDomain.BaseDirectory;
                string installed=Path.GetFullPath(Path.Combine(root,@"OpenRGB\OpenRGB.exe"));
                if(!String.Equals(actual,installed,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Port 6743 belongs to another application. Close it or configure the isolated Huntsman Local server.");
            }
        }
        private static int ListenerPid()
        {
            int length=0; uint result=GetExtendedTcpTable(IntPtr.Zero,ref length,false,2,3,0);
            if(result!=122 && result!=0) throw new IOException("Cannot inspect the local OpenRGB listener.");
            if(length<4 || length>1048576) throw new IOException("Invalid Windows TCP table size.");
            IntPtr memory=Marshal.AllocHGlobal(length);
            try
            {
                if(GetExtendedTcpTable(memory,ref length,false,2,3,0)!=0) throw new IOException("Cannot inspect the local OpenRGB listener.");
                int count=Marshal.ReadInt32(memory); if(count<0 || count>(length-4)/24) throw new IOException("Invalid Windows TCP table.");
                int pid=0;
                for(int i=0;i<count;i++)
                {
                    IntPtr row=IntPtr.Add(memory,4+24*i);
                    int port=((Marshal.ReadInt32(row,8)&255)<<8)|((Marshal.ReadInt32(row,8)>>8)&255);
                    if(port!=Port) continue;
                    byte[] address=BitConverter.GetBytes(Marshal.ReadInt32(row,4));
                    if(!new IPAddress(address).Equals(IPAddress.Loopback)) throw new IOException("OpenRGB's port must be bound only to 127.0.0.1.");
                    if(pid!=0) throw new IOException("Multiple OpenRGB listeners are ambiguous."); pid=Marshal.ReadInt32(row,20);
                }
                return pid;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        [DllImport("iphlpapi.dll",SetLastError=true)]
        private static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool sorted,int family,int tableClass,uint reserved);

        public void Dispose()
        {
            lock(gate)
            {
                if(disposed) return; disposed=true;
                if(stream!=null) stream.Dispose(); if(client!=null) client.Close();
                lock(ownerGate)
                {
                    if(registered) { clients--; registered=false; }
                    if(clients==0 && ownedServer!=null)
                    {
                        try { if(!ownedServer.HasExited) ownedServer.Kill(); } catch(InvalidOperationException) { }
                        finally { ownedServer.Dispose(); ownedServer=null; }
                    }
                }
            }
        }
    }
}
