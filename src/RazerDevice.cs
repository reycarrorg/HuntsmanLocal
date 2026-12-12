using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace RazerLocal
{
    public sealed class KeyboardState
    {
        public string Firmware;
        public int Brightness;
        public bool GameMode;
        public int DeviceMode;
        public int DeviceModeParameter;
        public string DevicePath;
    }

    public sealed class RazerDevice : IDisposable
    {
        private SafeFileHandle device;
        private OpenRgbLighting lighting;
        private readonly object sync=new object();
        public string DevicePath { get; private set; }
        public string LightingBackendName { get { return "OpenRGB 1.0 (local keyboard only)"; } }
        public void VerifyLightingConnection() {lock(sync) {if(lighting==null) throw new ObjectDisposedException("RazerDevice"); lighting.VerifyConnection();}}
        public const int Rows=6, Columns=18;

        [StructLayout(LayoutKind.Sequential)] private struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] private struct HidAttributes { public int Size; public ushort Vendor, Product, Version; }
        [StructLayout(LayoutKind.Sequential)] private struct HidCaps
        {
            public ushort Usage, Page, InputLength, OutputLength, FeatureLength;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=17)] public ushort[] Reserved;
            public ushort LinkNodes, InputButtons, InputValues, InputIndices, OutputButtons, OutputValues, OutputIndices, FeatureButtons, FeatureValues, FeatureIndices;
        }
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(SafeFileHandle handle,ref HidAttributes attributes);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle handle,out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data,out HidCaps caps);
        [DllImport("hid.dll",SetLastError=true)] private static extern bool HidD_SetFeature(SafeFileHandle handle,byte[] report,int length);
        [DllImport("hid.dll",SetLastError=true)] private static extern bool HidD_GetFeature(SafeFileHandle handle,byte[] report,int length);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid guid,IntPtr enumerator,IntPtr hwnd,uint flags);
        [DllImport("setupapi.dll",SetLastError=true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr info,ref Guid guid,uint index,ref InterfaceData data);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData data,IntPtr detail,uint length,out uint required,IntPtr info);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateFile(string path,uint access,uint sharing,IntPtr security,uint creation,uint flags,IntPtr template);

        public static List<string> Inventory()
        {
            List<string> found=new List<string>();
            Guid guid; HidD_GetHidGuid(out guid);
            IntPtr set=SetupDiGetClassDevs(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
            if(set==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                for(uint index=0;;index++)
                {
                    InterfaceData data=new InterfaceData { Size=Marshal.SizeOf(typeof(InterfaceData)) };
                    if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref data)) break;
                    uint required;
                    SetupDiGetDeviceInterfaceDetail(set,ref data,IntPtr.Zero,0,out required,IntPtr.Zero);
                    if(required<8) continue;
                    IntPtr detail=Marshal.AllocHGlobal((int)required);
                    try
                    {
                        Marshal.WriteInt32(detail,IntPtr.Size==8 ? 8 : 6);
                        if(!SetupDiGetDeviceInterfaceDetail(set,ref data,detail,required,out required,IntPtr.Zero)) continue;
                        string path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                        if(path.IndexOf("vid_1532&pid_0243",StringComparison.OrdinalIgnoreCase)<0 ||
                           path.IndexOf("mi_02",StringComparison.OrdinalIgnoreCase)<0) continue;
                        using(SafeFileHandle handle=CreateFile(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero))
                        {
                            if(handle.IsInvalid) continue;
                            HidAttributes attributes=new HidAttributes { Size=Marshal.SizeOf(typeof(HidAttributes)) };
                            if(!HidD_GetAttributes(handle,ref attributes) || attributes.Vendor!=0x1532 || attributes.Product!=0x0243) continue;
                            IntPtr preparsed;
                            if(!HidD_GetPreparsedData(handle,out preparsed)) continue;
                            try
                            {
                                HidCaps caps;
                                if(HidP_GetCaps(preparsed,out caps)>=0 && caps.Page==1 && caps.Usage==2 && caps.FeatureLength==91) found.Add(path);
                            }
                            finally { HidD_FreePreparsedData(preparsed); }
                        }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        public RazerDevice()
        {
            List<string> found=Inventory();
            if(found.Count!=1) throw new InvalidOperationException(found.Count==0 ? "Huntsman Tournament Edition is not connected or its control interface is unavailable." : "Multiple Huntsman Tournament Edition keyboards detected. Connect only one to configure it.");
            DevicePath=found[0];
            device=CreateFile(DevicePath,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            if(device.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        }

        // Defer opening the isolated SDK until the first explicit lighting request.
        private OpenRgbLighting Lighting
        {
            get {
                if (device == null || device.IsClosed) throw new ObjectDisposedException("RazerDevice");
                if (lighting == null) lighting = new OpenRgbLighting();
                return lighting;
            }
        }
        public static byte[] BuildReport(byte transaction,byte commandClass,byte command,byte[] arguments)
        {
            if(arguments==null || arguments.Length>80) throw new ArgumentException("Invalid Razer report arguments.");
            byte[] report=new byte[91];
            report[2]=transaction; report[6]=(byte)arguments.Length; report[7]=commandClass; report[8]=command;
            Array.Copy(arguments,0,report,9,arguments.Length);
            for(int index=3;index<=88;index++) report[89]^=report[index];
            return report;
        }

        private byte[] Exchange(byte transaction,byte commandClass,byte command,byte[] arguments)
        {
            lock(sync)
            {
                if(device==null || device.IsClosed) throw new ObjectDisposedException("RazerDevice");
                byte[] request=BuildReport(transaction,commandClass,command,arguments);
                if(!HidD_SetFeature(device,request,request.Length)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Keyboard rejected the USB feature request.");
                Thread.Sleep(5);
                for(int attempt=0;attempt<8;attempt++)
                {
                    byte[] response=new byte[91];
                    if(!HidD_GetFeature(device,response,response.Length)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot read the keyboard response.");
                    if(response[1]==1 || response[1]==0) { Thread.Sleep(5); continue; }
                    byte checksum=0; for(int index=3;index<=88;index++) checksum^=response[index];
                    if(response[0]!=0 || response[3]!=0 || response[4]!=0 || response[5]!=0 ||
                        response[6]>80 || checksum!=response[89] || response[7]!=commandClass || response[8]!=command || response[2]!=transaction)
                        throw new IOException("Keyboard reply identity/checksum did not match the request.");
                    if(response[1]!=2) throw new IOException("Keyboard returned status "+response[1]+" for command "+commandClass.ToString("X2")+":"+command.ToString("X2")+".");
                    return response;
                }
                throw new IOException("Keyboard remained busy; reconnect it and retry.");
            }
        }

        public KeyboardState ReadState()
        {
            byte[] firmware=Exchange(0xFF,0,0x81,new byte[2]);
            byte[] brightness=Exchange(0x3F,0x0F,0x84,new byte[] {1,5,0});
            byte[] mode=Exchange(0xFF,3,0x80,new byte[] {1,8,0});
            byte[] deviceMode=Exchange(0xFF,0,0x84,new byte[2]);
            return new KeyboardState {
                Firmware=firmware[9]+"."+firmware[10],
                Brightness=brightness[11], GameMode=mode[11]!=0, DevicePath=DevicePath,
                DeviceMode=deviceMode[9],DeviceModeParameter=deviceMode[10]
            };
        }

        public int ReadBrightness() { return ReadBrightness(1); }
        public int ReadBrightness(byte storage)
        {
            if(storage>1) throw new ArgumentOutOfRangeException("storage");
            return Exchange(0x3F,0x0F,0x84,new byte[] {storage,5,0})[11];
        }
        internal void StageBrightness(int value) { lock(sync) { Lighting.StageBrightness(value); } }
        public void SetBrightness(int value)
        {
            if(value<0 || value>255) throw new ArgumentOutOfRangeException("value");
            lock(sync) { Lighting.SetBrightness(value); }
        }
        public void SetGameMode(bool enabled) { Exchange(0xFF,3,0,new byte[] {1,8,(byte)(enabled ? 1 : 0)}); Thread.Sleep(100); }
        public void ApplyEffect(string mode,byte red,byte green,byte blue,byte red2,byte green2,byte blue2,int speed,bool reverse)
        {
            lock(sync) { Lighting.ApplyEffect(mode,red,green,blue,red2,green2,blue2,speed,reverse); }
        }

        public void WriteFrame(byte[][] pixels)
        {
            if(pixels==null || pixels.Length!=Rows || Array.Exists(pixels,x=>x==null || x.Length!=Columns*3))
                throw new ArgumentException("Expected six rows of 18 RGB colors.");
            lock(sync)
            {
                if(device==null || device.IsClosed) throw new ObjectDisposedException("RazerDevice");
                Lighting.WriteFrame(pixels);
            }
        }
        public void Dispose() { lock(sync) { if(lighting!=null) { lighting.Dispose(); lighting=null; } if(device!=null) { device.Dispose(); device=null; } } }
    }
}
