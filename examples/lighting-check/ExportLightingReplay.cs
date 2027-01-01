// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using RazerLocal;

internal static class ExportLightingReplay
{
    private static string[] Colors(byte[][] rows)
    {
        return Keycap.Keys.Select(key => {
            int pixel = key.Col * 3;
            byte[] row = rows[key.Row];
            return String.Format("#{0:X2}{1:X2}{2:X2}", row[pixel], row[pixel + 1], row[pixel + 2]);
        }).ToArray();
    }

    private static string ExampleLighting()
    {
        var cells = new StringBuilder();
        for (int row = 0; row < 6; row++)
            for (int col = 0; col < 18; col++)
                cells.AppendFormat("<DeviceCell><Row>{0}</Row><Col>{1}</Col></DeviceCell>", row, col);
        return "<LightingEffects><Version>3</Version><Mode>advanced</Mode><Name>Amber example</Name>" +
            "<EffectLayers><EffectLayer><Effect>static</Effect><Regions><EffectRegion><Cells><Item>" +
            "<Key><Device><Name>RAZER CYNOSA CHROMA</Name><Type>2</Type><Product_ID>554</Product_ID><Layout>1</Layout>" +
            "</Device></Key><Value><ArrayOfDeviceCell>" + cells + "</ArrayOfDeviceCell></Value></Item></Cells>" +
            "<Colors><RzColor><Red>255</Red><Green>195</Green><Blue>64</Blue></RzColor></Colors>" +
            "</EffectRegion></Regions></EffectLayer></EffectLayers></LightingEffects>";
    }

    private static void Main(string[] args)
    {
        string template = File.ReadAllText(args[0]);
        const string marker = "__LIGHTING_REPLAY__";
        if (!template.Contains(marker)) throw new InvalidDataException("Replay template marker is missing.");

        File.WriteAllText(args[2], ExampleLighting());
        var session = LightingCheckSession.FromFile(null);
        string sampleName = session.OriginalDescription;
        string[] sample = Colors(session.Render(0));
        session.Select(LightingSample.Wave);
        string[][] wave = Enumerable.Range(0, 40).Select(frame => Colors(session.Render(frame / 6.0))).ToArray();
        session.Select(LightingSample.Magenta);
        string[] magenta = Colors(session.Render(0));
        session.ChooseOriginal(args[2]);
        string chosenName = session.OriginalDescription;
        string[] chosen = Colors(session.Render(0));

        var data = new {
            keys = Keycap.Keys.Select(key => {
                RectangleF bounds = key.Bounds(920, 262);
                return new {
                    label = key.Legend, x = bounds.X / 9.2, y = bounds.Y / 2.62,
                    width = bounds.Width / 9.2, height = bounds.Height / 2.62
                };
            }).ToArray(),
            sampleName, sample, chosenName, chosen, wave, magenta,
            missing = ProfileLightingFile.Missing
        };
        string json = new JavaScriptSerializer().Serialize(data);
        File.WriteAllText(args[1], template.Replace(marker, json));
    }
}
