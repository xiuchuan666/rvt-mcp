using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// set_section_box turns millimetre bounds into a 3D view's section box. No tool could do that
/// before, so cutaway views were made by evaluating raw code. The handler checks the view kind and
/// the bounds, and proves the box it asked for before it commits.
/// </summary>
public class SetSectionBoxHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Views/SetSectionBoxHandler.cs",
        "src/shared/Handlers/Views/ViewLookup.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Set_box_writes_the_bounds_and_reports_them_in_mm()
    {
        var result = Probe.Value("set_box");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result.Value<bool>("active"));
        Assert.Equal(-500, result["data"]!["min_mm"]!.Value<double>(0), 1);
        Assert.Equal(8000, result["data"]!["max_mm"]!.Value<double>(2), 1);
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_view_name_resolves_the_3d_view()
    {
        var result = Probe.Value("set_box_by_name");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(30, result["data"]!.Value<long>("view_id"));
    }

    [Fact]
    public void Active_alone_switches_an_existing_box_off()
    {
        var result = Probe.Value("toggle_off");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result.Value<bool>("active"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void Bounds_with_active_false_set_the_box_and_leave_it_off()
    {
        // Revit switches a box on when new bounds are assigned; active=false must still win.
        var result = Probe.Value("bounds_off");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result.Value<bool>("active"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void An_active_state_revit_did_not_keep_fails_without_committing()
    {
        var result = Probe.Value("active_mismatch");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("active state", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_2d_view_is_refused()
    {
        var result = Probe.Value("not_3d");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("3D views only", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Bounds_whose_min_is_not_below_max_are_refused()
    {
        var result = Probe.Value("min_above_max");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("min must be below max", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Only_one_corner_is_refused()
    {
        var result = Probe.Value("partial_bounds");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Pass min and max together", result.Value<string>("error"));
    }

    [Fact]
    public void An_empty_request_is_refused()
    {
        var result = Probe.Value("nothing");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Pass min and max, active, or both", result.Value<string>("error"));
    }

    [Fact]
    public void A_box_revit_did_not_keep_fails_without_committing()
    {
        var result = Probe.Value("readback_mismatch");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not keep the section box", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    private const string Seam = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum ViewType { Undefined, FloorPlan, CeilingPlan, Elevation, Section, ThreeD, DraftingView, DrawingSheet, Schedule, ColumnSchedule, Legend, ProjectBrowser, SystemBrowser, AreaPlan, EngineeringPlan }
 public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public ElementId(long id){IntegerValue=(int)id;}
  public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class Transform { public static Transform Identity=new Transform(); public XYZ OfPoint(XYZ p)=>p; }
 public class BoundingBoxXYZ { public XYZ Min,Max; public Transform Transform; }
 public class Element { public ElementId Id; public string Name {get;set;}="" ; }
 public class View:Element { public ViewType ViewType; public bool IsTemplate; }
 public class View3D:View { private bool active; public bool IgnoreSet; public bool IgnoreActiveSet;
  public bool IsSectionBoxActive { get { return active; } set { if(!IgnoreActiveSet) active=value; } }
  private BoundingBoxXYZ Box;
  public BoundingBoxXYZ GetSectionBox()=>Box;
  // Measured on Revit 2027.4: assigning new bounds also switches the box on.
  public void SetSectionBox(BoundingBoxXYZ box){if(!IgnoreSet)Box=box; active=true;} }
 public class Document { public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public int Transactions;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null; }
 public class FilteredElementCollector { private Document Doc; private Type Kind;
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type kind){Kind=kind;return this;}
  public IEnumerable<T> Cast<T>() where T:Element => Doc.Items.Values.OfType<T>().Where(e=>Kind.IsAssignableFrom(e.GetType()));
 }
 public class Transaction:IDisposable { private Document Doc; private TransactionStatus Status;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Status=TransactionStatus.Started;return Status;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Status=TransactionStatus.RolledBack;return Status;}
  public TransactionStatus Commit(){Doc.Transactions++;Status=TransactionStatus.Committed;return Status;}
  public void Dispose(){if(HasStarted())RollBack();} }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; public View ActiveView; }
 public class UIApplication { public UIDocument ActiveUIDocument; }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data}; }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var plan=new View{Id=new ElementId(10),Name="Level 1",ViewType=ViewType.FloorPlan};
  var view3d=new View3D{Id=new ElementId(30),Name="Tunnel 3D",ViewType=ViewType.ThreeD};
  var stubborn=new View3D{Id=new ElementId(50),Name="Stubborn 3D",ViewType=ViewType.ThreeD,IgnoreSet=true};
  foreach(var v in new Element[]{plan,view3d,stubborn})doc.Items[v.Id.IntegerValue]=v;
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=plan}};
  var request=new JObject();
  switch(scenario){
   case "set_box": request["view_id"]=30; request["min"]=new JArray(-500,0,-2000); request["max"]=new JArray(9000,12000,8000); break;
   case "set_box_by_name": request["view_name"]="Tunnel 3D"; request["min"]=new JArray(-500,0,-2000); request["max"]=new JArray(9000,12000,8000); break;
   case "toggle_off": request["view_id"]=30; request["active"]=false;
    view3d.SetSectionBox(new BoundingBoxXYZ{Transform=Transform.Identity,Min=new XYZ(0,0,0),Max=new XYZ(1,1,1)}); view3d.IsSectionBoxActive=true; break;
   case "not_3d": request["view_id"]=10; request["active"]=true; break;
   case "min_above_max": request["view_id"]=30; request["min"]=new JArray(10,0,0); request["max"]=new JArray(0,10,10); break;
   case "partial_bounds": request["view_id"]=30; request["min"]=new JArray(0,0,0); break;
   case "bounds_off": request["view_id"]=30; request["min"]=new JArray(0,0,0); request["max"]=new JArray(100,100,100); request["active"]=false; break;
   case "active_mismatch": request["view_id"]=30; request["min"]=new JArray(0,0,0); request["max"]=new JArray(100,100,100); request["active"]=false; view3d.IgnoreActiveSet=true; break;
   case "nothing": request["view_id"]=30; break;
   case "readback_mismatch": request["view_id"]=50; request["min"]=new JArray(0,0,0); request["max"]=new JArray(100,100,100); break;
  }
  var r=new RvtMcp.Plugin.Handlers.SetSectionBoxHandler().Execute(app,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["active"]=view3d.IsSectionBoxActive;
  var box=view3d.GetSectionBox();
  result["boxMin"]=box==null?null:new JArray(Math.Round(box.Min.X*304.8,1),Math.Round(box.Min.Y*304.8,1),Math.Round(box.Min.Z*304.8,1));
  result["boxMax"]=box==null?null:new JArray(Math.Round(box.Max.X*304.8,1),Math.Round(box.Max.Y*304.8,1),Math.Round(box.Max.Z*304.8,1));
  result["transactions"]=doc.Transactions;
  return result.ToString();
 }
}
""";
}
