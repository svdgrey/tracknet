using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace TrackNet.Api.Monitoring;

// Reads only layout and known field bindings from the original Jasper templates.
// Java expressions are never executed. Unsupported expressions fail instead of losing data.
public sealed class LegacyReportWorkbook : IDisposable
{
    public sealed record MapLink(decimal? Latitude, decimal? Longitude);
    private sealed record Item(int X,int Y,int Width,int Height,string Text,bool Literal,int Size,bool Bold,string Align,string Vertical,bool Border,string BorderColor,string Pattern);
    private readonly XLWorkbook book=new();
    private readonly Dictionary<string,double[]> widths=new();
    private static readonly XNamespace Ns="http://jasperreports.sourceforge.net/jasperreports";
    private static readonly CultureInfo Culture=CultureInfo.InvariantCulture;
    public void Add(string template,string sheetName,Dictionary<string,object?> parameters,IReadOnlyList<Dictionary<string,object?>> rows,CancellationToken ct)
    {
        using var stream=typeof(LegacyReportWorkbook).Assembly.GetManifestResourceStream($"TrackNet.Api.Reports.Templates.{template}.jrxml") ?? throw new InvalidOperationException(template);
        var xml=XDocument.Load(stream).Root!;
        var bands=new Dictionary<string,List<Item>>();
        foreach(var name in new[]{"title","columnHeader","detail","summary"}){
            var band=xml.Element(Ns+name)?.Element(Ns+"band");var items=new List<Item>();
            foreach(var node in band?.Elements()??[]){
                var r=node.Element(Ns+"reportElement");if(r==null)continue;
                var t=node.Element(Ns+"textElement");var f=t?.Element(Ns+"font");var pen=node.Element(Ns+"box")?.Elements().FirstOrDefault(p=>(double?)p.Attribute("lineWidth")>0);
                var literal=node.Element(Ns+"text");var expression=node.Element(Ns+"textFieldExpression");
                items.Add(new((int)r.Attribute("x")!,(int)r.Attribute("y")!,(int)r.Attribute("width")!,(int)r.Attribute("height")!,
                    literal?.Value??expression?.Value??"",literal!=null,(int?)f?.Attribute("size")??10,(bool?)f?.Attribute("isBold")??false,
                    (string?)t?.Attribute("textAlignment")??"Left",(string?)t?.Attribute("verticalAlignment")??"Top",pen!=null,(string?)pen?.Attribute("lineColor")??"#000000",(string?)node.Attribute("pattern")??""));
            }
            bands[name]=items;
        }
        // Keep template labels and existing widths. Add a coordinate field after each address.
        void Insert(int edge,int width,string key,string group){
            foreach(var band in bands.Keys.ToArray())bands[band]=bands[band].Select(i=>i.X>=edge?i with{X=i.X+width}:
                i.X+i.Width>edge || (i.X+i.Width==edge&&(band is "title" or "summary"||i.Text==group))?i with{Width=i.Width+width}:i).ToList();
            var header=bands["columnHeader"].First(i=>i.Text==group);
            bands["columnHeader"].Add(new(edge,header.Y+15,width,15,"Координати",true,8,false,"Center","Middle",true,"#808080",""));
            bands["detail"].Add(new(edge,0,width,20,"$F{"+key+"}",false,8,false,"Left","Middle",true,"#808080",""));
        }
        if(template is "vehicles-trip2" or "vehicles-period-trip"){
            Insert(730,110,"end_coordinates","Кінець рейсу");Insert(560,110,"begin_coordinates","Початок рейсу");
        }
        if(template=="trackers-state"){
            foreach(var band in new[]{"columnHeader","detail"})bands[band]=bands[band].Select(i=>i.X==790?i with{Width=150}:i).ToList();
            bands["columnHeader"].Add(new(940,0,110,30,"Координати",true,8,false,"Center","Middle",true,"#808080",""));
            bands["detail"].Add(new(940,0,110,20,"$F{coordinates}",false,8,false,"Left","Middle",true,"#808080",""));
        }
        if(template=="vehicles-period-trip-sandm2"){
            foreach(var band in new[]{"columnHeader","detail"})bands[band]=bands[band].Select(i=>i.X==530&&i.Y>= (band=="detail"?0:77)?i with{Width=110}:
                i.X==760?i with{X=640}:i.X==430&&i.Width==370?i with{Width=250}:i).ToList();
            bands["columnHeader"].Add(new(680,77,120,30,"Координати",true,8,false,"Center","Middle",true,"#808080",""));
            bands["detail"].Add(new(680,0,120,20,"$F{coordinates}",false,8,false,"Left","Middle",true,"#000000",""));
        }
        var xs=bands.Values.SelectMany(i=>i).SelectMany(i=>new[]{i.X,i.X+i.Width}).Distinct().Order().ToArray();
        var sheet=book.AddWorksheet(sheetName);sheet.Style.Font.FontName="Arial";sheet.Style.Font.FontSize=10;sheet.ShowGridLines=false;
        var stored=new List<double>{20*43/256d};sheet.Column(1).Width=stored[0];
        for(var i=0;i<xs.Length-1;i++){var width=(xs[i+1]-xs[i])*43/256d;stored.Add(width);sheet.Column(i+2).Width=width;}
        stored.Add(20*43/256d);sheet.Column(stored.Count).Width=stored[^1];widths[sheetName]=stored.ToArray();
        var row=1;
        void Draw(string band,Dictionary<string,object?> data,int number){
            var items=bands[band];if(items.Count==0)return;
            var ys=items.SelectMany(i=>new[]{i.Y,i.Y+i.Height}).Distinct().Order().ToArray();var rowMap=new Dictionary<int,int>();
            for(var i=0;i<ys.Length-1;i++){
                rowMap[ys[i]]=row;
                if(items.Any(e=>e.Y<=ys[i]&&e.Y+e.Height>=ys[i+1])){sheet.Row(row).Height=ys[i+1]-ys[i];row++;}
            }
            rowMap[ys[^1]]=row;
            foreach(var item in items){
                ct.ThrowIfCancellationRequested();
                var range=sheet.Range(rowMap[item.Y],Array.IndexOf(xs,item.X)+2,rowMap[item.Y+item.Height]-1,Array.IndexOf(xs,item.X+item.Width)+1);
                if(range.RowCount()>1||range.ColumnCount()>1)range.Merge();
                range.Style.Font.FontSize=item.Size;range.Style.Font.Bold=item.Bold;range.Style.Alignment.WrapText=true;
                range.Style.Alignment.Horizontal=item.Align=="Center"?XLAlignmentHorizontalValues.Center:XLAlignmentHorizontalValues.Left;
                range.Style.Alignment.Vertical=item.Vertical=="Middle"?XLAlignmentVerticalValues.Center:XLAlignmentVerticalValues.Top;
                if(item.Border){range.Style.Border.OutsideBorder=XLBorderStyleValues.Thin;range.Style.Border.OutsideBorderColor=XLColor.FromHtml(item.BorderColor);}
                var cell=range.FirstCell();var value=Value(item,data,parameters,number);
                if(value is MapLink link){
                    if(link.Latitude is >=-90 and <=90&&link.Longitude is >=-180 and <=180){
                        var label=FormattableString.Invariant($"{link.Latitude:0.######}, {link.Longitude:0.######}");cell.Value=label;
                        cell.SetHyperlink(new XLHyperlink("https://www.google.com/maps/search/?api=1&query="+Uri.EscapeDataString(label)));cell.Style.Font.FontColor=XLColor.Blue;cell.Style.Font.Underline=XLFontUnderlineValues.Single;
                    }
                }else if(value is DateTime time){
                    if(item.Pattern.StartsWith("за ")||item.Pattern.StartsWith("на "))cell.Value=time.ToString(item.Pattern,Culture);
                    else{cell.Value=time;cell.Style.NumberFormat.Format=(item.Pattern.Length>0?item.Pattern:"dd.MM.yyyy HH:mm").Replace("HH","hh");}
                }else if(value is IConvertible&&value is not string&&value is not bool){cell.Value=Convert.ToDouble(value,Culture);if(item.Pattern.Length>0)cell.Style.NumberFormat.Format=item.Pattern;}
                else cell.Value=value?.ToString()??"";
            }
        }
        Draw("title",[],0);Draw("columnHeader",[],0);
        for(var i=0;i<rows.Count;i++)Draw("detail",rows[i],i+1);
        Draw("summary",[],rows.Count);
        sheet.PageSetup.PaperSize=(int)xml.Attribute("pageWidth")!>1000?XLPaperSize.A3Paper:XLPaperSize.A4Paper;
        sheet.PageSetup.PageOrientation=XLPageOrientation.Landscape;sheet.PageSetup.FitToPages(1,0);
        sheet.PageSetup.Margins.Left=sheet.PageSetup.Margins.Right=sheet.PageSetup.Margins.Top=sheet.PageSetup.Margins.Bottom=20d/72;
        sheet.PageSetup.PrintAreas.Add(1,1,row-1,stored.Count);
    }
    private static object? Value(Item item,Dictionary<string,object?> data,Dictionary<string,object?> parameters,int number){
        if(item.Literal)return item.Text;
        if(item.Text.Contains("Звіт сформований"))return "Звіт сформований: "+TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).ToString("dd.MM.yyyy HH:mm",Culture);
        if(item.Text.Contains("SimpleDateFormat")&&item.Text.Contains("since_time"))return $"{(item.Text.TrimStart().StartsWith("\"з ")?"з":"с")} {((DateTime)parameters["since_time"]!):HH:mm dd.MM.yyyy} по  {((DateTime)parameters["till_time"]!):HH:mm dd.MM.yyyy}";
        var match=Regex.Match(item.Text.Trim(),@"^\$([FPV])\{([^}]+)\}(\s*/\s*10)?$");
        if(!match.Success)throw new InvalidOperationException("Unsupported legacy report expression: "+item.Text);
        var key=match.Groups[2].Value;
        object? result=match.Groups[1].Value=="V"?number:(match.Groups[1].Value=="P"?parameters:data).GetValueOrDefault(key);
        if(match.Groups[3].Success&&result!=null)result=Convert.ToDouble(result,Culture)/10;
        return result;
    }
    public byte[] Save(){using var stream=new MemoryStream();book.SaveAs(stream);stream.Position=0;
        using(var package=SpreadsheetDocument.Open(stream,true))foreach(var sheet in package.WorkbookPart!.Workbook.Sheets!.Elements<Sheet>()){
            var part=(WorksheetPart)package.WorkbookPart.GetPartById(sheet.Id!);var values=widths[sheet.Name!];
            foreach(var column in part.Worksheet.Elements<Columns>().SelectMany(c=>c.Elements<Column>()))if(column.Min!.Value<=values.Length)column.Width=values[(int)column.Min.Value-1];
        }return stream.ToArray();}
    public void Dispose()=>book.Dispose();
}
