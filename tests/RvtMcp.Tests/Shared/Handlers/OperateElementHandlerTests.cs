using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// operate_element used to hide, unhide, isolate and colour in whatever view happened to be active.
/// A sheet is often active while a plan or 3D view is the one to change, and Revit refuses both
/// operations there, so the tool now takes viewId and answers an unsupported view with a readable
/// error instead of letting the native exception escape.
/// </summary>
public class OperateElementHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Elements/OperateElementHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Hide_targets_the_named_view_not_the_active_one()
    {
        var result = Probe.Value("hide_named_view");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result["data"]!.Value<int>("count"));
        Assert.Equal(30, result["data"]!.Value<long>("view_id"));
        Assert.Equal(0, result.Value<int>("activeHidden"));
        Assert.Equal(2, result.Value<int>("sectionHidden"));
    }

    [Fact]
    public void Hide_without_view_id_keeps_the_active_view()
    {
        var result = Probe.Value("hide_active_view");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("activeHidden"));
        Assert.Equal(0, result.Value<int>("sectionHidden"));
    }

    [Fact]
    public void Hide_in_a_sheet_is_refused_with_the_supported_views()
    {
        var result = Probe.Value("hide_sheet_refused");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("does not support", error);
        Assert.Contains("plan", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_view_template_is_refused()
    {
        var result = Probe.Value("template_refused");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("template", result.Value<string>("error"));
    }

    [Fact]
    public void An_unknown_view_id_is_a_readable_failure()
    {
        var result = Probe.Value("missing_view");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("No view with id 99", result.Value<string>("error"));
    }

    [Fact]
    public void Select_ignores_the_view_and_still_selects()
    {
        var result = Probe.Value("select_named_view_ok");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("selected"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Setcolor_writes_overrides_in_the_named_view()
    {
        var result = Probe.Value("setcolor_named_view");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("overrides"));
        Assert.Equal(0, result.Value<int>("activeOverrides"));
        Assert.Equal("10,20,30", result.Value<string>("overrideColor"));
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
 public class Element { public ElementId Id; public string Name {get;set;}="" ; }
 public class Color { public byte Red,Green,Blue; public Color(byte r,byte g,byte b){Red=r;Green=g;Blue=b;} }
 public class OverrideGraphicSettings { public Color Line,Surface;
  public void SetProjectionLineColor(Color c){Line=c;} public void SetSurfaceForegroundPatternColor(Color c){Surface=c;} }
 public class View:Element { public ViewType ViewType; public bool IsTemplate;
  public List<int> Hidden=new List<int>(); public List<int> Isolated=new List<int>();
  public Dictionary<int,OverrideGraphicSettings> Overrides=new Dictionary<int,OverrideGraphicSettings>();
  public void HideElements(ICollection<ElementId> ids){foreach(var id in ids)Hidden.Add(id.IntegerValue);}
  public void UnhideElements(ICollection<ElementId> ids){foreach(var id in ids)Hidden.Remove(id.IntegerValue);}
  public void IsolateElementsTemporary(ICollection<ElementId> ids){Isolated=new List<int>(ids.Select(i=>i.IntegerValue));}
  public void SetElementOverrides(ElementId id,OverrideGraphicSettings settings){Overrides[id.IntegerValue]=settings;}
 }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>();
  public int Transactions;
  public View ActiveView;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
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
 public class Selection { public List<int> Selected=new List<int>(); public void SetElementIds(ICollection<ElementId> ids){Selected=new List<int>(ids.Select(i=>i.IntegerValue));} }
 public class UIDocument { public Document Document; public View ActiveView; public Selection Selection=new Selection(); }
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
  var active=new View{Id=new ElementId(10),Name="Level 1",ViewType=ViewType.FloorPlan};
  var sheet=new View{Id=new ElementId(20),Name="A101",ViewType=ViewType.DrawingSheet};
  var section=new View{Id=new ElementId(30),Name="A-A",ViewType=ViewType.Section};
  var template=new View{Id=new ElementId(40),Name="Plan Template",ViewType=ViewType.FloorPlan,IsTemplate=true};
  foreach(var v in new[]{active,sheet,section,template})doc.Items[v.Id.IntegerValue]=v;
  doc.ActiveView=active;
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=active}};
  var request=new JObject{["operation"]="hide",["elementIds"]=new JArray(101,102)};
  if(scenario=="hide_named_view")request["viewId"]=30;
  if(scenario=="hide_sheet_refused")request["viewId"]=20;
  if(scenario=="template_refused")request["viewId"]=40;
  if(scenario=="missing_view")request["viewId"]=99;
  if(scenario=="select_named_view_ok"){request["operation"]="select";request["viewId"]=20;}
  if(scenario=="setcolor_named_view"){request["operation"]="setcolor";request["viewId"]=30;request["r"]=10;request["g"]=20;request["b"]=30;}
  var r=new RvtMcp.Plugin.Handlers.OperateElementHandler().Execute(app,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["activeHidden"]=active.Hidden.Count;
  result["sectionHidden"]=section.Hidden.Count;
  result["transactions"]=doc.Transactions;
  result["selected"]=app.ActiveUIDocument.Selection.Selected.Count;
  result["overrides"]=section.Overrides.Count;
  result["activeOverrides"]=active.Overrides.Count;
  var first=section.Overrides.Values.FirstOrDefault(o=>o.Line!=null);
  result["overrideColor"]=first==null?null:first.Line.Red+","+first.Line.Green+","+first.Line.Blue;
  return result.ToString();
 }
}
""";
}
