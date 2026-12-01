using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// set_detail_draw_order moves detail elements through Revit's draw order. The handler validates
/// the view and every id before it writes, so a wrong id changes nothing instead of reordering
/// part of the selection.
/// </summary>
public class SetDetailDrawOrderHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Annotations/SetDetailDrawOrderHandler.cs",
        "src/shared/Handlers/Views/ViewLookup.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    /// <summary>Same seam compiled as Revit 2024+, where the handler verifies the read-back order.</summary>
    private static readonly Lazy<Func<string, JObject>> Probe2024 =
        new(() => HandlerProbe.Compile(Seam, new[]
        {
            "src/shared/Handlers/Annotations/SetDetailDrawOrderHandler.cs",
            "src/shared/Handlers/Views/ViewLookup.cs",
            "src/shared/Infrastructure/RevitCompat.cs",
        }, new[] { "REVIT2024_OR_GREATER", "REVIT2024" }));

    [Fact]
    public void Bring_to_front_moves_the_element_to_the_top()
    {
        var result = Probe.Value("bring_to_front");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(11, result["drawOrder"]!.Last!.Value<int>());
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void Send_to_back_moves_the_element_to_the_bottom()
    {
        var result = Probe.Value("send_to_back");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(13, result["drawOrder"]![0]!.Value<int>());
    }

    [Fact]
    public void An_id_that_is_not_a_detail_element_fails_and_changes_nothing()
    {
        var result = Probe.Value("offender");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("99", error);
        Assert.Contains("Nothing was changed", error);
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal("11,12,13", result.Value<string>("drawOrderText"));
    }

    [Fact]
    public void A_3d_view_is_refused()
    {
        var result = Probe.Value("three_d_view");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("2D view", result.Value<string>("error"));
    }

    [Fact]
    public void A_sheet_is_refused()
    {
        var result = Probe.Value("sheet");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("2D view", result.Value<string>("error"));
    }

    [Fact]
    public void An_unknown_operation_is_refused_with_the_accepted_ones()
    {
        var result = Probe.Value("bad_operation");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("bring_to_front", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void An_inactive_view_is_activated_for_the_change_and_restored()
    {
        // Revit ignores the detail-order utility unless the view is active; the handler activates
        // it for the transaction and puts the previous view back.
        var result = Probe.Value("inactive_view");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(11, result["drawOrder"]!.Last!.Value<int>());
        Assert.False(result["data"]!.Value<bool>("view_was_active"));
        Assert.Equal(10, result.Value<int>("activeViewId"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_view_that_cannot_be_activated_is_refused()
    {
        var result = Probe.Value("activation_refused");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("could not activate", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal("11,12,13", result.Value<string>("drawOrderText"));
    }

    [Fact]
    public void A_silent_no_op_fails_instead_of_reporting_success()
    {
        var result = Probe2024.Value("move_ignored");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("nothing was changed", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
        Assert.Equal("11,12,13", result.Value<string>("drawOrderText"));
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
 public class ElementId { public int IntegerValue; public long Value { get { return IntegerValue; } } public ElementId(int id){IntegerValue=id;} public ElementId(long id){IntegerValue=(int)id;}
  public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class Element { public ElementId Id; public string Name {get;set;}="" ; }
 public class View:Element { public ViewType ViewType; public bool IsTemplate; }
 public class View3D:View {}
 public class Document { public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public int Transactions;
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null; }
 public class FilteredElementCollector { private Document Doc; private Type Kind;
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector(Document doc,ElementId viewId){Doc=doc;}
  public FilteredElementCollector OfClass(Type kind){Kind=kind;return this;}
  public FilteredElementCollector WhereElementIsNotElementType(){return this;}
  public System.Collections.Generic.IEnumerator<Element> GetEnumerator()=>Doc.Items.Values.GetEnumerator();
  public IEnumerable<T> Cast<T>() where T:Element => Doc.Items.Values.OfType<T>().Where(e=>Kind.IsAssignableFrom(e.GetType())); }
 public static class DetailElementOrderUtils {
  public static List<int> Order=new List<int>{11,12,13};
  public static HashSet<int> DetailIds=new HashSet<int>{11,12,13};
  public static UIDocument ActiveUi;
  public static bool IgnoreMoves;
  private static bool IsActive(View view)=>ActiveUi!=null&&ActiveUi.ActiveView!=null&&ActiveUi.ActiveView.Id.IntegerValue==view.Id.IntegerValue;
  public static bool AreDetailElements(Document doc,View view,ICollection<ElementId> ids)=>ids.All(i=>DetailIds.Contains(i.IntegerValue));
  public static bool IsDetailElement(Document doc,View view,ElementId id)=>DetailIds.Contains(id.IntegerValue);
  public static IList<ElementId> GetDrawOrderForDetails(View view,ISet<ElementId> ids){var list=new List<ElementId>();foreach(var i in Order)if(ids.Any(x=>x.IntegerValue==i))list.Add(new ElementId(i));return list;}
  private static void MoveToEnd(int id){Order.Remove(id);Order.Add(id);}
  private static void MoveToStart(int id){Order.Remove(id);Order.Insert(0,id);}
  public static void BringToFront(Document doc,View view,ICollection<ElementId> ids){if(IgnoreMoves||!IsActive(view))return;foreach(var id in ids)MoveToEnd(id.IntegerValue);}
  public static void SendToBack(Document doc,View view,ICollection<ElementId> ids){if(IgnoreMoves||!IsActive(view))return;foreach(var id in ids.Reverse())MoveToStart(id.IntegerValue);}
  public static void BringForward(Document doc,View view,ICollection<ElementId> ids){if(IgnoreMoves||!IsActive(view))return;foreach(var id in ids){var at=Order.IndexOf(id.IntegerValue);if(at>=0&&at<Order.Count-1){Order.RemoveAt(at);Order.Insert(at+1,id.IntegerValue);}}}
  public static void SendBackward(Document doc,View view,ICollection<ElementId> ids){if(IgnoreMoves||!IsActive(view))return;foreach(var id in ids){var at=Order.IndexOf(id.IntegerValue);if(at>0){Order.RemoveAt(at);Order.Insert(at-1,id.IntegerValue);}}}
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
 public class UIDocument { public Document Document; private View active; public bool RefuseActivation;
  public View ActiveView { get { return active; } set { if(RefuseActivation && value != null && value.Name.StartsWith("Locked")) throw new InvalidOperationException("Revit cannot activate " + value.Name); active=value; } } }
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
  DetailElementOrderUtils.Order=new List<int>{11,12,13};
  var doc=new Document();
  var section=new View{Id=new ElementId(10),Name="A-A",ViewType=ViewType.Section};
  var sheet=new View{Id=new ElementId(20),Name="A101",ViewType=ViewType.DrawingSheet};
  var threeD=new View{Id=new ElementId(30),Name="3D",ViewType=ViewType.ThreeD};
  var other=new View{Id=new ElementId(15),Name="B-B",ViewType=ViewType.Section};
  var locked=new View{Id=new ElementId(16),Name="Locked section",ViewType=ViewType.Section};
  foreach(var v in new Element[]{section,sheet,threeD,other,locked})doc.Items[v.Id.IntegerValue]=v;
  // The three detail elements exist in the document too, so the view-wide read-back sees the
  // whole order and a silent no-op cannot look like a success.
  foreach(var detailId in new int[]{11,12,13})doc.Items[detailId]=new Element{Id=new ElementId(detailId),Name="Detail "+detailId};
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=section}};
  DetailElementOrderUtils.ActiveUi=app.ActiveUIDocument;
  DetailElementOrderUtils.IgnoreMoves=false;
  var request=new JObject{["view_id"]=10,["elementIds"]=new JArray(11),["operation"]="bring_to_front"};
  switch(scenario){
   case "send_to_back": request["elementIds"]=new JArray(13); request["operation"]="send_to_back"; break;
   case "offender": request["elementIds"]=new JArray(11,99); break;
   case "three_d_view": request["view_id"]=30; break;
   case "sheet": request["view_id"]=20; break;
   case "bad_operation": request["operation"]="shuffle"; break;
   case "inactive_view": request["view_id"]=15; break;
   case "activation_refused": request["view_id"]=16; app.ActiveUIDocument.RefuseActivation=true; break;
   case "move_ignored": DetailElementOrderUtils.IgnoreMoves=true; break;
  }
  var r=new RvtMcp.Plugin.Handlers.SetDetailDrawOrderHandler().Execute(app,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["drawOrder"]=new JArray(DetailElementOrderUtils.Order);
  result["drawOrderText"]=string.Join(",",DetailElementOrderUtils.Order);
  result["transactions"]=doc.Transactions;
  result["activeViewId"]=app.ActiveUIDocument.ActiveView.Id.IntegerValue;
  return result.ToString();
 }
}
""";
}
