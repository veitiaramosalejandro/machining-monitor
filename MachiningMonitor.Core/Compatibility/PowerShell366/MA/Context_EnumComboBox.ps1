# Hit-test the native drop-down list to show help for the hovered option.
if(-not ('MachiningMonitor.ContextEnumComboBox' -as [type])) {
 Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace MachiningMonitor {
 public sealed class ContextEnumComboBox : ComboBox {
  [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
  [StructLayout(LayoutKind.Sequential)] private struct ComboInfo {
   public int Size; public Rect Item,Button; public int ButtonState;
   public IntPtr Combo,Edit,List;
  }
  [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr h,ref ComboInfo info);
  [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h,out Rect rect);
  [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern IntPtr Send(IntPtr h,int msg,IntPtr w,IntPtr l);
  private readonly Timer hoverTimer = new Timer();
  private readonly ToolTip optionTip = new ToolTip();
  private int hovered = -1;
  public string[] OptionDescriptions { get; set; }
  public int HoveredOptionIndex { get { return hovered; } }
  public string VisibleOptionDescription { get; private set; }
  public ContextEnumComboBox() {
   hoverTimer.Interval=100;
   hoverTimer.Tick += delegate { UpdateOptionHover(); };
   optionTip.ShowAlways=true;
   optionTip.AutoPopDelay=15000;
  }
  protected override void OnDropDown(EventArgs e) {
   ClearOptionTip(); base.OnDropDown(e); hoverTimer.Start();
  }
  protected override void OnDropDownClosed(EventArgs e) {
   hoverTimer.Stop(); ClearOptionTip(); base.OnDropDownClosed(e);
  }
  private void ClearOptionTip() {
   optionTip.Hide(this); hovered=-1; VisibleOptionDescription=null;
  }
  // Polling also detects scrolling while the pointer stays over the list.
  public void UpdateOptionHover() { UpdateOptionHoverAt(Cursor.Position); }
  public void UpdateOptionHoverAt(Point p) {
   if(IsDisposed || !DroppedDown) { ClearOptionTip(); return; }
   ComboInfo info=new ComboInfo(); info.Size=Marshal.SizeOf(typeof(ComboInfo));
   Rect r;
   if(!GetComboBoxInfo(Handle,ref info) || !GetWindowRect(info.List,out r)) { ClearOptionTip(); return; }
   if(p.X<r.Left || p.X>=r.Right || p.Y<r.Top || p.Y>=r.Bottom) { ClearOptionTip(); return; }
   int x=p.X-r.Left,y=p.Y-r.Top;
   long hit=Send(info.List,0x01a9,IntPtr.Zero,new IntPtr((y<<16)|(x&0xffff))).ToInt64();
   int index=(int)(hit&0xffff);
   if((hit&0xffff0000)!=0 || index>=Items.Count) { ClearOptionTip(); return; }
   if(hovered==index) return;
   ClearOptionTip(); hovered=index;
   if(OptionDescriptions==null || index>=OptionDescriptions.Length || String.IsNullOrEmpty(OptionDescriptions[index])) return;
   VisibleOptionDescription=OptionDescriptions[index];
   Point anchor=PointToClient(new Point(p.X+18,p.Y+22));
   optionTip.Show(Wrap(VisibleOptionDescription),this,anchor,15000);
  }
  private static string Wrap(string text) {
   string result="";
   while(text.Length>70) {
    int split=text.LastIndexOf(' ',70); if(split<=0) split=70;
    result+=text.Substring(0,split).TrimEnd()+Environment.NewLine;
    text=text.Substring(split).TrimStart();
   }
   return result+text;
  }
  protected override void Dispose(bool disposing) {
   if(disposing) { hoverTimer.Stop(); hoverTimer.Dispose(); optionTip.Dispose(); }
   base.Dispose(disposing);
  }
 }
}
'@
}
