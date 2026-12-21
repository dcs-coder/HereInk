using System;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace HereInk
{
    internal sealed partial class App
    {
        private InkOptions controls=new InkOptions();
        private Window settingsWindow;
        private static readonly int[] ids={11,12,14,15,16};
        private readonly string[] boundKeys=new string[5];
        private static readonly string[] backups={"QIG","JHY","DVM","PBU","NFRKGX"};

        private void UnbindKeys()
        {
            for(int i=0;i<ids.Length;i++) {
                if(boundKeys[i]!=null) Native.UnregisterHotKey(messages.Handle,ids[i]);
                boundKeys[i]=null;
            }
        }
        // Register requested keys first, so fallback bindings cannot steal
        // a later explicit choice. Only permit fallback on startup or cancel.
        private string BindKeys(InkOptions value,bool fallback)
        {
            for(int i=0;i<ids.Length;i++) {
                uint mods,vk;
                string key=value.Keys[i];
                if(InkOptions.Parse(key,out mods,out vk) && Native.RegisterHotKey(messages.Handle,ids[i],0x4000|mods,vk))
                    boundKeys[i]=key;
                else if(!fallback) {
                    UnbindKeys();
                    return key+" 已被占用，请换一组快捷键。";
                }
            }
            if(fallback) {
                for(int i=0;i<ids.Length;i++) if(boundKeys[i]==null) {
                    string key=Register(messages.Handle,ids[i],backups[i]);
                    if(key!=null) boundKeys[i]=key.Replace(" ","");
                }
            }
            return null;
        }
        private void UpdateKeys()
        {
            draw=boundKeys[0]; clear=boundKeys[1]; dualKey=boundKeys[2];
            if(tray==null) return;
            var items=tray.ContextMenuStrip.Items;
            string[] labels={"切换画笔","清除笔迹","双光标画笔（实验）","固定上一笔","选择图形"};
            int[] positions={0,1,4,5,6};
            for(int i=0;i<labels.Length;i++) items[positions[i]].Text=labels[i]+"      "+(boundKeys[i]??"未绑定");
            tray.Text="圈这里  ·  "+(draw??"单击标注")+" 标注   "+(clear??"右键菜单")+" 清除";
            if(pen!=null) pen.UpdateHint(dualKey,controls.SwapButtons);
        }
        private void EditControls()
        {
            if(settingsWindow!=null) { settingsWindow.Activate(); return; }
            if(stopping || preview!=null || takingPreview || (overlay!=null && overlay.TextMode)) return;
            if(card!=null) card.Close();
            releasedToDesktop=true;
            ReleaseDrawing();
            if(pen!=null) pen.Hide();
            bool saved=false;
            var view=new InkOptions { LaunchMode=launchMode, FixMs=controls.FixMs, HoldMs=controls.HoldMs, ToggleMs=controls.ToggleMs, SwapButtons=controls.SwapButtons };
            for(int i=0;i<ids.Length;i++) view.Keys[i]=boundKeys[i]??controls.Keys[i];
            settingsWindow=InkOptions.CreateWindow(view,delegate(InkOptions next) {
                string error=BindKeys(next,false);
                if(error!=null) return error;
                int before=launchMode;
                try {
                    ChangeLaunchMode(next.LaunchMode);
                    next.Save();
                } catch(Exception e) {
                    UnbindKeys();
                    try { ChangeLaunchMode(before); }
                    catch(Exception rollback) { return "请检查启动方式。"+rollback.GetBaseException().Message; }
                    return "未能保存设置。"+e.GetBaseException().Message;
                }
                controls=next;
                if(overlay!=null) overlay.Options=controls;
                saved=true;
                return null;
            });
            // Let the editor record and exchange the user's existing shortcuts.
            UnbindKeys();
            try { settingsWindow.ShowDialog(); }
            finally {
                settingsWindow=null;
                if(!stopping) {
                    if(!saved) BindKeys(controls,true);
                    UpdateKeys();
                    RefreshPen();
                }
            }
        }
        private string GuideText()
        {
            string daily=controls.ToggleMs==0 ? "快捷键切换日常画笔" : "单独长按 Ctrl "+(controls.ToggleMs/1000.0)+" 秒，开启或退出日常画笔";
            string hold=controls.HoldMs==0 ? "长按圆盘已关闭" : "左键按住 "+(controls.HoldMs/1000.0)+" 秒，滑向图形，松开选中";
            string fix=controls.FixMs==0 ? "自动固定已关闭" : "笔画或文字按住左键 "+(controls.FixMs/1000.0)+" 秒变黄并固定";
            return daily+"。\n单击画圈，拖动画线，双击写字。\n"+hold+"。\n移动调大小，左键放置，右键取消。\n"+fix+"。\n"+
                (controls.SwapButtons ? "两种模式都用右键清空，中键退出。" : "两种模式都用中键清空，右键退出。");
        }
    }
}
