using System;
using NAudio.CoreAudioApi;

namespace RazerLocal
{
    // Reads Windows' render-endpoint level through NAudio. No microphone, audio
    // buffers, recordings or file writes are involved; created only for Audio meter.
    public sealed class SystemAudioMeter : IDisposable
    {
        private readonly object gate=new object();
        private MMDeviceEnumerator enumerator;
        private MMDevice device;
        private DateTime nextRefresh=DateTime.MinValue;
        private double smoothed;
        public string LastError {get;private set;}
        public static void MicrophoneAction(string action)
        {
            using(MMDeviceEnumerator devices=new MMDeviceEnumerator())
            using(MMDevice mic=devices.GetDefaultAudioEndpoint(DataFlow.Capture,Role.Communications)) {
                string choice=action.Trim().ToUpperInvariant();
                if(choice=="TOGGLE") mic.AudioEndpointVolume.Mute=!mic.AudioEndpointVolume.Mute;
                else if(choice=="MUTE") mic.AudioEndpointVolume.Mute=true;
                else if(choice=="UNMUTE") mic.AudioEndpointVolume.Mute=false;
                else if(choice=="UP" || choice=="DOWN") mic.AudioEndpointVolume.MasterVolumeLevelScalar=Math.Max(0,Math.Min(1,mic.AudioEndpointVolume.MasterVolumeLevelScalar+(choice=="UP" ? 0.05f : -0.05f)));
                else throw new ArgumentException("Unsupported microphone action.");
            }
        }
        public double ReadLevel()
        {
            lock(gate) {
              try {
                if(DateTime.UtcNow>=nextRefresh) {
                    if(device!=null) device.Dispose(); if(enumerator!=null) enumerator.Dispose();
                    enumerator=new MMDeviceEnumerator(); device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
                    nextRefresh=DateTime.UtcNow.AddSeconds(5);
                }
                if(device==null) return 0;
                double peak=device.AudioMeterInformation.MasterPeakValue;
                peak=Math.Max(0,Math.Min(1,peak));
                smoothed=peak>smoothed ? peak : smoothed*0.85;
                LastError=null;
                return Math.Min(1,Math.Sqrt(smoothed));
              } catch(Exception ex) {
                LastError=ex.Message; smoothed=0; nextRefresh=DateTime.UtcNow.AddSeconds(3);
                if(device!=null) {try {device.Dispose();} catch {} device=null;}
                if(enumerator!=null) {try {enumerator.Dispose();} catch {} enumerator=null;}
                return 0;
              }
            }
        }
        public void Dispose() {lock(gate) {if(device!=null){device.Dispose();device=null;} if(enumerator!=null){enumerator.Dispose();enumerator=null;} nextRefresh=DateTime.MinValue;smoothed=0;}}
    }
}
