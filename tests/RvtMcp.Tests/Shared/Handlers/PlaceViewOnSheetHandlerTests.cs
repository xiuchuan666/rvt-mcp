using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// place_view_on_sheet puts the viewport at the requested sheet point, else at the fixed default
/// point it always used, and returns where it went (#47). A view already on the target sheet is moved
/// to the requested point instead of being placed again, which is what the Revit 2027.4 field check
/// found missing: there was no tool to nudge a placed viewport.
/// </summary>
public class PlaceViewOnSheetHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Sheets/PlaceViewOnSheetHandler.cs",
        "src/shared/Handlers/Sheets/SheetPointInput.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Theory]
    [InlineData("requested_snake", "requested", 200.0, 400.0)]
    [InlineData("requested_camel", "requested", 200.0, 400.0)]
    [InlineData("title_block", "default_point", 304.8, 228.6)] // not the title block centre
    [InlineData("no_title_block", "default_point", 304.8, 228.6)]
    public void Places_the_viewport_and_returns_its_centre_in_mm(string scenario, string placement, double u, double v)
    {
        var result = Probe.Value(scenario);
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(placement, result["data"]!.Value<string>("placement"));
        Assert.Equal(u, result["data"]!["center"]!.Value<double>("u"), 1);
        Assert.Equal(v, result["data"]!["center"]!.Value<double>("v"), 1);
        Assert.Equal(1, result.Value<int>("viewports"));
    }

    [Fact]
    public void One_coordinate_alone_is_refused_before_the_transaction()
    {
        var result = Probe.Value("lone_x");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("both xMm and yMm", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void An_already_placed_viewport_moves_by_the_requested_amount()
    {
        var result = Probe.Value("move_existing");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));

        var data = result["data"]!;
        Assert.Equal("moved", data.Value<string>("placement"));
        Assert.True(data.Value<bool>("moved"));
        Assert.Equal(100.0, data["before_sheet_mm"]!.Value<double>("u"), 1);
        Assert.Equal(50.0, data["before_sheet_mm"]!.Value<double>("v"), 1);
        Assert.Equal(420.0, data["after_sheet_mm"]!.Value<double>("u"), 1);
        Assert.Equal(297.0, data["after_sheet_mm"]!.Value<double>("v"), 1);
        // No second viewport was created for a view that was already there.
        Assert.Equal(1, result.Value<int>("viewports"));
    }

    [Fact]
    public void A_pinned_viewport_is_refused_with_a_readable_reason_and_nothing_moves()
    {
        var result = Probe.Value("pinned");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("pinned", result.Value<string>("error"));
        Assert.Contains("Unpin", result.Value<string>("error"));
        // The viewport is still where it was, and no move transaction was started.
        Assert.Equal(100.0, result["center"]!["u"]!.Value<double>(), 1);
        Assert.Equal(50.0, result["center"]!["v"]!.Value<double>(), 1);
        Assert.Equal(0, result.Value<int>("move_transactions"));
    }

    [Fact]
    public void A_view_already_placed_on_another_sheet_says_where_it_is()
    {
        var result = Probe.Value("placed_elsewhere");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("already placed on sheet", result.Value<string>("error"));
        Assert.Contains("A-OTHER", result.Value<string>("error"));
    }

    [Fact]
    public void An_unknown_view_id_is_a_readable_failure()
    {
        var result = Probe.Value("unknown_view");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("not found", result.Value<string>("error"));
    }

    [Fact]
    public void Moving_without_coordinates_leaves_the_viewport_where_it_is()
    {
        var result = Probe.Value("already_placed_no_point");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("already_placed", result["data"]!.Value<string>("placement"));
        Assert.False(result["data"]!.Value<bool>("moved"));
        Assert.Equal(0, result.Value<int>("move_transactions"));
    }

    // Doubles model sheet creation with a title block whose bounding box is known, viewport creation at
    // a given point and SetBoxCenter. They do not model Revit's sheet geometry or its regeneration.
    private const string Seam = """
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum BuiltInCategory { INVALID=-1,OST_TitleBlocks=-2000280 }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class BoundingBoxXYZ { public XYZ Min,Max; }
 public class Category { public ElementId Id; }
 public class Element { public ElementId Id; public virtual string Name {get;set;}="" ; public Category Category; public int Owner=-1; public BoundingBoxXYZ Box; public bool Pinned;
  public BoundingBoxXYZ get_BoundingBox(View v)=>Box; }
 public class ElementType:Element {}
 public class FamilySymbol:ElementType {}
 public class View:Element {}
 public class ViewSheet:View { public string SheetNumber;
  public static ViewSheet Create(Document doc,ElementId titleBlockType){
   var sheet=doc.Add(new ViewSheet());
   if(titleBlockType!=ElementId.InvalidElementId)
    doc.Add(new Element{Category=new Category{Id=new ElementId((int)BuiltInCategory.OST_TitleBlocks)},Owner=sheet.Id.IntegerValue,
     Box=new BoundingBoxXYZ{Min=new XYZ(2/304.8,-1/304.8,0),Max=new XYZ(842/304.8,593/304.8,0)}});
   return sheet; }
  public ICollection<ElementId> GetAllViewports()=>Document.Current==null
   ?new List<ElementId>()
   :Document.Current.Items.Values.OfType<Viewport>().Where(v=>v.SheetId==Id).Select(v=>v.Id).ToList();
 }
 public class Viewport:Element { public XYZ Center; public ElementId ViewId; public ElementId SheetId;
  public static bool CanAddViewToSheet(Document doc,ElementId sheet,ElementId view)=>!doc.Items.Values.Any(e=>e is Viewport v&&v.ViewId==view);
  public static Viewport Create(Document doc,ElementId sheet,ElementId view,XYZ point)=>doc.Add(new Viewport{Center=point,ViewId=view,SheetId=sheet,Owner=sheet.IntegerValue});
  public XYZ GetBoxCenter()=>Center;
  public void SetBoxCenter(XYZ point){ if(Pinned) throw new InvalidOperationException("pinned"); Center=point; } }
 public class Document {
  public static Document Current;
  public Dictionary<int,Element> Items=new Dictionary<int,Element>(); public int Transactions,MoveTransactions,NextId=1000;
  public Document(){Current=this;}
  public T Add<T>(T e) where T:Element {if(e.Id==null)e.Id=new ElementId(NextId++);Items[e.Id.IntegerValue]=e;return e;}
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
  public void Regenerate(){}
 }
 public class FilteredElementCollector:IEnumerable<Element> {
  private Document Doc; private ElementId View; private List<Func<Element,bool>> Rules=new List<Func<Element,bool>>();
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector(Document doc,ElementId view){Doc=doc;View=view;}
  public FilteredElementCollector OfCategory(BuiltInCategory bic){Rules.Add(e=>e.Category!=null&&e.Category.Id.IntegerValue==(int)bic);return this;}
  public FilteredElementCollector OfClass(Type t){Rules.Add(e=>t.IsInstanceOfType(e));return this;}
  public FilteredElementCollector WhereElementIsElementType(){Rules.Add(e=>e is ElementType);return this;}
  public FilteredElementCollector WhereElementIsNotElementType(){Rules.Add(e=>!(e is ElementType));return this;}
  public Element FirstElement()=>this.FirstOrDefault();
  public IEnumerator<Element> GetEnumerator()=>Doc.Items.Values.Where(e=>View==null||e.Owner==View.IntegerValue).Where(e=>Rules.All(r=>r(e))).ToList().GetEnumerator();
  IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
 }
 public class Transaction:IDisposable {
  private Document Doc; private string Name; private TransactionStatus Status; private Dictionary<int,Element> Snapshot;
  public Transaction(Document doc,string name){Doc=doc;Name=name;}
  public TransactionStatus Start(){Doc.Transactions++;Snapshot=new Dictionary<int,Element>(Doc.Items);return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Doc.Items=Snapshot;return Status=TransactionStatus.RolledBack;}
  public TransactionStatus Commit(){if(Name.Contains("Move"))Doc.MoveTransactions++;return Status=TransactionStatus.Committed;}
  public void Dispose(){if(HasStarted())RollBack();}
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 static Document Doc; static UIApplication App;
 public static string Run(string scenario){
  Doc=new Document(); App=new UIApplication{ActiveUIDocument=new UIDocument{Document=Doc}};
  Doc.Add(new View{Id=new ElementId(10),Name="North"});
  Doc.Add(new FamilySymbol{Id=new ElementId(20),Category=new Category{Id=new ElementId((int)BuiltInCategory.OST_TitleBlocks)}});
  var request=new JObject{["viewId"]=10,["sheetNumber"]="T-1"};
  if(scenario=="requested_snake"){request["x_mm"]=200;request["y_mm"]=400;}
  if(scenario=="requested_camel"){request["xMm"]=200;request["yMm"]=400;}
  if(scenario=="lone_x")request["x_mm"]=200;
  if(scenario=="unknown_view")request["viewId"]=999;
  if(scenario.StartsWith("move_")||scenario=="pinned"||scenario=="already_placed_no_point"){
   // The sheet and viewport already exist; the view is on it.
   var sheet=Doc.Add(new ViewSheet{Id=new ElementId(30),SheetNumber="T-1",Name="Sheet"});
   Doc.Add(new Viewport{Id=new ElementId(40),ViewId=new ElementId(10),SheetId=sheet.Id,Center=new XYZ(100/304.8,50/304.8,0),Owner=sheet.Id.IntegerValue,Pinned=scenario=="pinned"});
   request["sheetId"]=30;
   if(scenario!="already_placed_no_point"){request["x_mm"]=420;request["y_mm"]=297;}
  }
  if(scenario=="placed_elsewhere"){
   var other=Doc.Add(new ViewSheet{Id=new ElementId(31),SheetNumber="A-OTHER",Name="Other"});
   var target=Doc.Add(new ViewSheet{Id=new ElementId(32),SheetNumber="T-1",Name="Sheet"});
   Doc.Add(new Viewport{Id=new ElementId(41),ViewId=new ElementId(10),SheetId=other.Id,Center=new XYZ(1,1,0),Owner=other.Id.IntegerValue});
   request["sheetId"]=32;
  }
  var r=new RvtMcp.Plugin.Handlers.PlaceViewOnSheetHandler().Execute(App,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["transactions"]=Doc.Transactions; result["move_transactions"]=Doc.MoveTransactions;
  result["viewports"]=Doc.Items.Values.Count(e=>e is Viewport);
  var vp=Doc.Items.Values.OfType<Viewport>().FirstOrDefault();
  result["center"]=vp==null?null:new JObject{["u"]=Math.Round(vp.Center.X*304.8,1),["v"]=Math.Round(vp.Center.Y*304.8,1)};
  return result.ToString();
 }
}
""";
}
