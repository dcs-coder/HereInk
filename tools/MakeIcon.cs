using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
class MakeIcon
{
    public static void Main(string[] args)
    {
        int[] sizes = {16,20,24,32,40,48,64,128,256};
        byte[][] images = new byte[sizes.Length][];
        int i = 0;
        foreach (int size in sizes)
        using (Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (Graphics g = Graphics.FromImage(b))
        using (MemoryStream stream = new MemoryStream())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size/64f, size/64f);
            g.TranslateTransform(32,32);
            g.RotateTransform(-19);
            using (Pen p = new Pen(Color.White,12))
            using (Pen p2 = new Pen(Color.FromArgb(248,39,65),8))
            {
                g.DrawEllipse(p,-25,-18,50,36); g.DrawEllipse(p2,-25,-18,50,36);
                g.FillEllipse(Brushes.White,-8,-8,16,16); g.FillEllipse(p2.Brush,-5,-5,10,10);
            }
            b.Save(stream,ImageFormat.Png); images[i++] = stream.ToArray();
        }
        using (var w = new BinaryWriter(File.Create(args[0])))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int pos=6+16*sizes.Length;
            for(i=0;i<sizes.Length;i++){
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(pos); pos+=images[i].Length;
            }
            foreach(byte[] bytes in images) w.Write(bytes);
        }
    }
}
