using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KeySkin
{
    internal sealed partial class Studio
    {
        void WireTracks()
        {
            void Reset()
            {
                double w=HasCurrentPreview?(previewData.SavedTrack?.Width??previewData.Span*100):40;
                double x=HasCurrentPreview?(previewData.SavedTrack?.Center??previewData.TrackCenterX*100):50;
                SetTrack(x,w);
            }
            Toggle("Tracks").Click+=(s,e)=>{if(On("Tracks"))Reset();Changed();};
            Click("TrackReset",()=>{Toggle("Tracks").IsChecked=false;Reset();Changed();});
            Click("TrackLeft",()=>{SetTrack(0,Get<Slider>("TrackWidthSlider").Value);Changed();});
            Click("TrackRight",()=>{SetTrack(100,Get<Slider>("TrackWidthSlider").Value);Changed();});
            Click("TrackMiddle",()=>{SetTrack(50,Get<Slider>("TrackWidthSlider").Value);Changed();});
            foreach(string name in new[]{"TrackWidth","TrackCenter"})
            {
                var slider=Get<Slider>(name+"Slider");
                slider.ValueChanged+=(s,e)=>{
                    if(internalChange)return;
                    SetTrack(Get<Slider>("TrackCenterSlider").Value,Get<Slider>("TrackWidthSlider").Value);
                    Changed();
                };
                Box(name).TextChanged+=(s,e)=>{
                    if(internalChange)return;
                    if(BatchSettings.Number(Box(name).Text,slider.Minimum,slider.Maximum,out var n))
                    {
                        internalChange=true;slider.Value=n;internalChange=false;
                    }
                    Changed();
                };
            }
            stage.MoveGroup=(center,width)=>{if(!Busy){SetTrack(center,width);Changed();}};
        }
        void SetTrack(double center,double width)
        {
            bool before=internalChange;
            internalChange=true;
            width=Math.Round(Math.Max(TrackLayout.Minimum,Math.Min(100,width)),1);
            center=Math.Round(Math.Max(width/2,Math.Min(100-width/2,center)),2);
            Get<Slider>("TrackCenterSlider").Value=center;
            Get<Slider>("TrackWidthSlider").Value=width;
            Box("TrackWidth").Text=Num(width);
            Box("TrackCenter").Text=Num(center);
            internalChange=before;
        }
        TrackLayout TrackValues()
        {
            if(!On("Tracks") || !BatchSettings.Number(Box("TrackCenter").Text,0,100,out var x)
                || !BatchSettings.Number(Box("TrackWidth").Text,TrackLayout.Minimum,100,out var w)
                || x<w*.5 || x>100-w*.5)return null;
            return new TrackLayout(x,w);
        }
        void UpdateTrackTip()
        {
            bool on=On("Tracks");
            Show("TrackOptions",on);
            var hint=Text("TrackTip");
            bool unsupported=HasCurrentPreview && !previewData.CanMoveTrack;
            hint.Foreground=Color(unsupported?"Warn":"Dim");
            hint.Text=unsupported?"仅纯直轨可调。斜轨或异形皮肤请关闭此项后转换。":
                on?"拖动轨道移动，拖动两侧调宽。按画面百分比应用到本批所有键数。":
                "整组左右移动或改变宽度，保持音符高度和判定线高度。";
        }
    }

    internal sealed partial class Stage
    {
        internal Action<double,double> MoveGroup;
        TrackLayout layout,dragStart;
        TrackLayout.Map map;
        bool trackEditing;
        int trackDrag;
        internal void SetTracks(PreviewData data,TrackLayout value,bool edit)
        {
            if(data==null || !data.CanMoveTrack || data.Span<=.001 || data.Span>3 || data.TrackCenterX< -1 || data.TrackCenterX>2)
                value=null;
            else if(value==null && data.NeedsPlacement)
                value=data.SavedTrack;
            if(data!=source || layout?.Center!=value?.Center || layout?.Width!=value?.Width)
            {
                layout=value;
                map=value==null?null:new TrackLayout.Map(value,data.TrackCenterX,data.Span);
                track=null;
            }
            trackEditing=edit && layout!=null;
        }
        MatrixTransform TrackTransform()
        {
            double c=area.Left+map.SourceCenter*area.Width;
            return new MatrixTransform(map.Factor,0,0,1,area.Left+area.Width*layout.Center/100-c*map.Factor,0);
        }
        Rect TrackBox => new Rect(area.Left+layout.Left*.01*area.Width,area.Top,layout.Width*.01*area.Width,area.Height);
        void DrawTrackHandles(DrawingContext dc)
        {
            var rect=TrackBox;
            var mint=Ink("#5DE7CA");
            var stroke=new Pen(mint,1.25);
            dc.DrawRectangle(Ink("#075DE7CA"),null,rect);
            foreach(double x in new[]{rect.Left,rect.Right})
            {
                dc.DrawLine(stroke,new Point(x,area.Top),new Point(x,area.Bottom));
                dc.DrawRoundedRectangle(mint,null,new Rect(x-3,area.Top+area.Height*.5-15,6,30),3,3);
            }
            double mid=rect.Left+rect.Width/2;
            var pen=new Pen(Ink("#895DE7CA"),1){DashStyle=DashStyles.Dash};
            dc.DrawLine(pen,new Point(mid,area.Top),new Point(mid,area.Bottom));
            if(rect.Width>54)
            {
                double y=area.Top+20;
                dc.DrawRoundedRectangle(Ink("#E610302F"),stroke,new Rect(mid-21,y-10,42,20),9,9);
                dc.DrawLine(stroke,new Point(mid-11,y),new Point(mid+11,y));
                foreach(int sign in new[]{-1,1}) foreach(int vert in new[]{-1,1})
                    dc.DrawLine(stroke,new Point(mid+11*sign,y),new Point(mid+7*sign,y+4*vert));
            }
        }
        int TrackHit(Point p)
        {
            if(!trackEditing || layout==null || !area.Contains(p) || Target(p)>=0)return 0;
            var rect=TrackBox;
            double reach=Math.Min(8,rect.Width*.28);
            if(Math.Abs(p.X-rect.Left)<reach)return -1;
            if(Math.Abs(p.X-rect.Right)<reach)return 1;
            return rect.Contains(p)?2:0;
        }
        Cursor TrackCursor(Point p)
        {
            int hitPart=trackDrag!=0?trackDrag:TrackHit(p);
            return hitPart==2?Cursors.ScrollWE:hitPart!=0?Cursors.SizeWE:Cursors.Arrow;
        }
        bool BeginTrack(Point p)
        {
            trackDrag=TrackHit(p);
            if(trackDrag==0)return false;
            dragStart=layout;CaptureMouse();return true;
        }
        void MoveTrack(Point p)
        {
            double diff=(p.X-origin.X)*100/Math.Max(1,area.Width);
            double left=dragStart.Left,right=left+dragStart.Width;
            if(trackDrag==2)
            {
                double center=dragStart.Center+diff;
                if(Math.Abs(center-50)<.7 && (Keyboard.Modifiers&ModifierKeys.Alt)==0)center=50;
                MoveGroup?.Invoke(Math.Round(center,1),dragStart.Width);
            }
            else
            {
                if(trackDrag<0)left=Clamp(left+diff,0,right-TrackLayout.Minimum);
                else right=Clamp(right+diff,left+TrackLayout.Minimum,100);
                MoveGroup?.Invoke((left+right)/2,right-left);
            }
        }
    }
}
