using System;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// create_filled_region_type copies an existing filled region type, makes it a solid (or named
/// pattern) fill in the requested colour and clears masking, so coloured detail areas - geology
/// bands, ground layers, highlight patches - can be drawn with revit_create_filled_region.
/// </summary>
public class CreateFilledRegionTypeHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Annotations/CreateFilledRegionTypeHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void A_solid_type_is_created_with_the_requested_colour()
    {
        var result = Probe.Value("solid_default");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("types"));
        var created = result["created"]!;
        Assert.Equal("Geology - Sand 2", created.Value<string>("name"));
        Assert.Equal(3, created.Value<long>("foreground"));
        Assert.Equal("242,228,200", created.Value<string>("color"));
        Assert.False(created.Value<bool>("masking"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_named_hatch_pattern_is_used_when_given()
    {
        var result = Probe.Value("named_pattern");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal("ANSI31", result["created"]!.Value<string>("pattern"));
        Assert.Equal(7, result["created"]!.Value<long>("foreground"));
    }

    [Fact]
    public void A_name_already_in_use_is_refused_before_anything_is_copied()
    {
        var result = Probe.Value("duplicate_name");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("already exists", result.Value<string>("error"));
        Assert.Equal(1, result.Value<int>("types"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void An_unknown_pattern_lists_the_available_drafting_patterns()
    {
        var result = Probe.Value("unknown_pattern");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("No drafting fill pattern named 'Nope'", error);
        Assert.Contains("ANSI31", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void A_colour_component_out_of_range_is_refused()
    {
        var result = Probe.Value("bad_color");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("0 to 255", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Without_an_existing_type_there_is_nothing_to_copy()
    {
        var result = Probe.Value("no_source_type");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("No filled region type exists to copy", result.Value<string>("error"));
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
 public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }
 public enum FillPatternTarget { Drafting, Model }
 public class ElementId { public int IntegerValue; public ElementId(int id){IntegerValue=id;} public ElementId(long id){IntegerValue=(int)id;}
  public static ElementId InvalidElementId=new ElementId(-1);
  public override bool Equals(object o)=>o is ElementId e&&e.IntegerValue==IntegerValue; public override int GetHashCode()=>IntegerValue;
  public static bool operator==(ElementId a,ElementId b)=>Equals(a,b); public static bool operator!=(ElementId a,ElementId b)=>!Equals(a,b); }
 public class Color { public byte Red,Green,Blue; public Color(byte r,byte g,byte b){Red=r;Green=g;Blue=b;} }
 public class Element { public ElementId Id; public string Name {get;set;}="" ; }
 public class ElementType:Element {}
 public class FilledRegionType:ElementType {
  public ElementId ForegroundPatternId=ElementId.InvalidElementId;
  public Color ForegroundPatternColor=new Color(0,0,0);
  public ElementId BackgroundPatternId=ElementId.InvalidElementId;
  public bool IsMasking;
  private Document Doc;
  public FilledRegionType(Document doc){Doc=doc;}
  public ElementType Duplicate(string name){
   if(Doc.Types.Any(t=>string.Equals(t.Name,name,StringComparison.OrdinalIgnoreCase)))
    throw new ArgumentException("The name is already in use for this element type.","name");
   var copy=new FilledRegionType(Doc){Id=new ElementId(Doc.NextId++),Name=name,ForegroundPatternId=ForegroundPatternId,
    ForegroundPatternColor=ForegroundPatternColor,BackgroundPatternId=BackgroundPatternId,IsMasking=IsMasking};
   Doc.Types.Add(copy);return copy;
  }
 }
 public class FillPattern { public bool IsSolidFill; public FillPatternTarget Target; }
 public class FillPatternElement:Element { public FillPattern Pattern;
  public FillPattern GetFillPattern()=>Pattern;
  public static FillPatternElement GetFillPatternElementByName(Document doc,FillPatternTarget target,string name)
   =>doc.Patterns.FirstOrDefault(p=>p.Pattern.Target==target&&string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
 }
 public class Document { public List<FilledRegionType> Types=new List<FilledRegionType>(); public List<FillPatternElement> Patterns=new List<FillPatternElement>();
  public int NextId=500; public int Transactions; }
 public class FilteredElementCollector { private Document Doc; private Type Kind;
  public FilteredElementCollector(Document doc){Doc=doc;}
  public FilteredElementCollector OfClass(Type kind){Kind=kind;return this;}
  public IEnumerable<T> Cast<T>() where T:Element => Kind==typeof(FilledRegionType)?Doc.Types.Cast<T>():Doc.Patterns.Cast<T>();
 }
 public class Transaction:IDisposable { private Document Doc; private TransactionStatus Status; private int TypesBefore;
  public Transaction(Document doc,string name){Doc=doc;}
  public TransactionStatus Start(){TypesBefore=Doc.Types.Count;Status=TransactionStatus.Started;return Status;}
  public bool HasStarted()=>Status==TransactionStatus.Started;
  public TransactionStatus RollBack(){while(Doc.Types.Count>TypesBefore)Doc.Types.RemoveAt(Doc.Types.Count-1);Status=TransactionStatus.RolledBack;return Status;}
  public TransactionStatus Commit(){Doc.Transactions++;Status=TransactionStatus.Committed;return Status;}
  public void Dispose(){if(HasStarted())RollBack();} }
}
namespace Autodesk.Revit.UI { public class UIApplication { public UIDocument ActiveUIDocument; } public class UIDocument { public Document Document; } }
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult { public bool Success;public string Error;public object Data;
  public static CommandResult Fail(string error)=>new CommandResult{Error=error};
  public static CommandResult Ok(object data)=>new CommandResult{Success=true,Data=data}; }
}
public static class Probe {
 public static string Run(string scenario){
  var doc=new Document();
  var solid=new FillPatternElement{Id=new ElementId(3),Name="<Solid fill>",Pattern=new FillPattern{IsSolidFill=true,Target=FillPatternTarget.Drafting}};
  var hatch=new FillPatternElement{Id=new ElementId(7),Name="ANSI31",Pattern=new FillPattern{IsSolidFill=false,Target=FillPatternTarget.Drafting}};
  doc.Patterns.Add(solid);doc.Patterns.Add(hatch);
  var source=new FilledRegionType(doc){Id=new ElementId(100),Name="Sand",ForegroundPatternId=solid.Id,IsMasking=true};
  doc.Types.Add(source);
  var request=new JObject{["name"]="Geology - Sand 2",["r"]=242,["g"]=228,["b"]=200};
  switch(scenario){
   case "named_pattern": request["pattern_name"]="ANSI31"; break;
   case "duplicate_name": request["name"]="Sand"; break;
   case "unknown_pattern": request["pattern_name"]="Nope"; break;
   case "bad_color": request["r"]=300; break;
   case "no_source_type": doc.Types.Clear(); break;
  }
  var app=new UIApplication{ActiveUIDocument=new UIDocument{Document=doc}};
  var r=new RvtMcp.Plugin.Handlers.CreateFilledRegionTypeHandler().Execute(app,request.ToString());
  var result=JObject.FromObject(new{success=r.Success,error=r.Error,data=r.Data});
  result["types"]=doc.Types.Count;
  result["transactions"]=doc.Transactions;
  var created=doc.Types.FirstOrDefault(t=>t.Name!="Sand");
  result["created"]=created==null?null:new JObject{
   ["name"]=created.Name,["foreground"]=created.ForegroundPatternId.IntegerValue,
   ["color"]=created.ForegroundPatternColor.Red+","+created.ForegroundPatternColor.Green+","+created.ForegroundPatternColor.Blue,
   ["masking"]=created.IsMasking,
   ["pattern"]=doc.Patterns.FirstOrDefault(p=>p.Id==created.ForegroundPatternId)?.Name};
  return result.ToString();
 }
}
""";
}
