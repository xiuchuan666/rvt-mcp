using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// set_view_crop reads the crop box from a <c>bounds</c> object or from JSON text in the same key (the
/// older <c>bounds_json</c> spelling), and reports <c>bounds_updated</c> only when it actually applied a
/// box. The Revit 2027.4 field check found a <c>bounds</c> object reported success while nothing moved,
/// because the handler read a key the server never sent.
/// </summary>
public class SetViewCropHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Views/SetViewCropHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void A_bounds_object_updates_the_crop_box()
    {
        var result = Probe.Value("bounds_object");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("bounds_updated"));
        Assert.Equal(5000.0, result["crop"]!.Value<double>("max_x_mm"), 1);
        Assert.Equal(3000.0, result["crop"]!.Value<double>("max_y_mm"), 1);
    }

    [Fact]
    public void Bounds_json_text_in_the_same_key_is_accepted()
    {
        var result = Probe.Value("bounds_json_text");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("bounds_updated"));
        Assert.Equal(5000.0, result["crop"]!.Value<double>("max_x_mm"), 1);
    }

    [Fact]
    public void The_older_bounds_json_key_is_still_read()
    {
        var result = Probe.Value("legacy_bounds_json_key");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("bounds_updated"));
        Assert.Equal(2500.0, result["crop"]!.Value<double>("max_x_mm"), 1);
    }

    [Fact]
    public void Enabled_and_visible_alone_change_no_bounds_and_say_so()
    {
        var result = Probe.Value("flags_only");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("bounds_updated"));
        Assert.True(result["data"]!.Value<bool>("crop_active"));
        Assert.False(result["data"]!.Value<bool>("crop_visible"));
    }

    [Fact]
    public void Bounds_text_that_is_not_an_object_is_a_readable_failure()
    {
        var result = Probe.Value("bad_bounds_text");
        Assert.False(result.Value<bool>("success"));
        Assert.Contains("bounds", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("crop_assignments"));
    }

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
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class XYZ { public double X,Y,Z; public XYZ(double x,double y,double z){X=x;Y=y;Z=z;} }
 public class BoundingBoxXYZ { public XYZ Min,Max; }
 public class Element { public ElementId Id; public virtual string Name {get;set;}="" ; public BoundingBoxXYZ Box;
  public BoundingBoxXYZ get_BoundingBox(View v)=>Box; }
 public class View:Element { public bool IsTemplate; public bool CropBoxActive; public bool CropBoxVisible; public BoundingBoxXYZ CropBox;
  public static int Assignments; }
 public enum TransactionStatus { Uninitialized,Started,Committed,RolledBack }
 public class Document {
  public Dictionary<int,Element> Items=new Dictionary<int,Element>();
  public Element GetElement(ElementId id)=>Items.TryGetValue(id.IntegerValue,out var e)?e:null;
 }
 public class Transaction:IDisposable {
  private Document Doc; private TransactionStatus Status; private Dictionary<int,Element> Snapshot;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){Snapshot=new Dictionary<int,Element>(Doc.Items);return Status=TransactionStatus.Started;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){Doc.Items=Snapshot;return Status=TransactionStatus.RolledBack;}
  public TransactionStatus Commit()=>Status=TransactionStatus.Committed;
  public void Dispose(){if(HasStarted())RollBack();}
 }
}
namespace Autodesk.Revit.UI { public class UIDocument { public Document Document; public View ActiveView; } public class UIApplication { public UIDocument ActiveUIDocument; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data};
 }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var view=new View{Id=new ElementId(10),Name="Plan"};
  doc.Items[10]=view;
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc,ActiveView=view}};
  var request=new JObject{["view_id"]=10};
  if(scenario=="bounds_object")
   request["bounds"]=new JObject{["min_x_mm"]=0,["min_y_mm"]=0,["min_z_mm"]=0,["max_x_mm"]=5000,["max_y_mm"]=3000,["max_z_mm"]=0};
  if(scenario=="bounds_json_text")
   request["bounds"]="{\"min_x_mm\":0,\"min_y_mm\":0,\"max_x_mm\":5000,\"max_y_mm\":3000}";
  if(scenario=="legacy_bounds_json_key")
   request["bounds_json"]="{\"min_x_mm\":0,\"min_y_mm\":0,\"max_x_mm\":2500,\"max_y_mm\":1500}";
  if(scenario=="bad_bounds_text") request["bounds"]="not json";
  if(scenario=="flags_only"){request["enabled"]=true;request["visible"]=false;}
  var before=view.CropBox;
  var r=new RvtMcp.Plugin.Handlers.SetViewCropHandler().Execute(app,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["crop"]=view.CropBox==null?null:new JObject{
   ["max_x_mm"]=Math.Round(view.CropBox.Max.X*304.8,1),["max_y_mm"]=Math.Round(view.CropBox.Max.Y*304.8,1)};
  result["crop_assignments"]=ReferenceEquals(before,view.CropBox)?0:1;
  return result.ToString();
 }
}
""";
}
