using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

internal sealed class ItemPictures(string folder,OnlineIcons? online=null)
{
    public string Folder { get; }=folder;
    private readonly Dictionary<uint,ImageSource> cache=[];
    private readonly Dictionary<uint,ImageSource?> equipment=[];
    public void Clear(){cache.Clear();portraits.Clear();equipment.Clear();}
    public ImageSource? Gear(uint id,bool feather=false)
    {
        if(equipment.TryGetValue(id,out var picture))return picture;
        if(equipment.Count>=128)equipment.Remove(equipment.Keys.First());
        var resource=feather ? ItemIconCatalog.Find(id) : ItemIconCatalog.Gear(id);
        if(resource==null)return null;
        string file=$"{resource}.png";
        return equipment[id]=Read($"{id}.png") ?? Read(file,"resource") ??
            (feather ? null : FromTree(file,"equipment")) ?? FromTree(file,"prop") ?? Read(file) ?? online?.Get(file,false);
    }
    private readonly Dictionary<uint,ImageSource?> portraits=[];
    public ImageSource? Portrait(uint speciesId)
    {
        if(portraits.TryGetValue(speciesId,out var result))return result;
        if(portraits.Count>=64)portraits.Remove(portraits.Keys.First());
        var direct=$"{speciesId}.png";
        var mapped=ItemIconCatalog.PortraitName(speciesId) ?? direct;
        return portraits[speciesId]=Read(direct) ?? (mapped!=direct ? Read(mapped) : null)
            ?? FromTree(mapped,"petHeadIcon") ?? FromTree(mapped,"challengeIcon") ??
            (ItemIconCatalog.PortraitName(speciesId)!=null?online?.Get(mapped,true):null);
    }
    public static bool Local(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && path.Length>2 && path[1]==':' &&
                new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable && Directory.Exists(path) &&
                (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    public ImageSource Get(GameInventoryItem item)=>Get(item.ItemId,item.Name,item.Category,ItemIconCatalog.Find(item.ItemId));
    public ImageSource Get(ShopOffer offer)=>Get(offer.ItemId,offer.Name,offer.Category,offer.IconId);
    private ImageSource Get(uint id,string name,string category,uint? iconId=null)
    {
        if (cache.TryGetValue(id,out var image)) return image;
        if (cache.Count>=256) cache.Remove(cache.Keys.First());
        return cache[id]=Read($"{id}.png") ?? (iconId is uint icon ? Read($"{icon}.png","resource")
            ?? FromTree($"{icon}.png","prop") ?? Read($"{icon}.png") ?? online?.Get($"{icon}.png",false,Symbol(name,category)) : null) ?? Symbol(name,category);
    }
    private ImageSource? FromTree(string name,string group)=>
        Read(name,group) ?? Read(name,"icon",group) ?? Read(name,"assets","icon",group);
    private ImageSource? Read(string name,params string[] parts)
    {
        string directory=Folder;
        if (!Local(directory) || name!=Path.GetFileName(name)) return null;
        foreach(var part in parts)
        {
            directory=Path.Combine(directory,part);
            if (!Local(directory))return null;
        }
        try
        {
            var file=new FileInfo(Path.Combine(directory,name));
            if (!file.Exists || file.Length is <32 or >1048576 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            using var input=file.OpenRead();
            return DecodePng(input);
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or FormatException or System.Runtime.InteropServices.COMException)
        { return null; }
    }

    internal static BitmapSource? DecodePng(Stream input)
    {
        var png=new PngBitmapDecoder(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
        var frame=png.Frames[0];
        if (frame.PixelWidth is <1 or >512 || frame.PixelHeight is <1 or >512) return null;
        var source=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);
        int stride=source.PixelWidth*4;
        var bytes=new byte[stride*source.PixelHeight];
        source.CopyPixels(bytes,stride,0);
        var copy=BitmapSource.Create(source.PixelWidth,source.PixelHeight,96,96,PixelFormats.Pbgra32,null,bytes,stride);
        copy.Freeze();
        return copy;
    }

    private static readonly Dictionary<string,DrawingImage> symbols=[];
    private static ImageSource Symbol(string name,string category)
    {
        string kind=category=="宝石" ? "材料" : name.Contains("药") ? "药水" : name.Contains("礼包") || name.Contains("礼盒") ? "礼包" :
            category is "制作书" or "消耗品" or "材料" ? category : "其他";
        if (symbols.TryGetValue(kind,out var cached)) return cached;
        var (color,shape,lines)=kind switch
        {
            "制作书"=>("#346CB5","M8,6 H24 V26 H8 Q5,24 8,21 Z","M8,21 H23 M11,10 H20 M11,14 H17 M11,7 V20"),
            "材料"=>("#167D74","M4,13 L10,6 H22 L28,13 L16,27 Z","M5,13 H27 M11,7 L13,13 L16,25 L20,13 L17,7"),
            "药水"=>("#9B4EAD","M12,5 H20 V9 H19 V13 A8,8 0 1 1 13,13 V9 H12 Z","M13,9 H19 M9,19 Q13,16 17,19 T23,19 M13,22 L15,24"),
            "礼包"=>("#BF5140","M5,11 H27 V16 H25 V26 H7 V16 H5 Z M16,11 C2,10 12,0 16,11 C20,0 30,10 16,11 Z","M6,16 H26 M16,11 V26"),
            "消耗品"=>("#AD6533","M5,16 A11,11 0 1 0 27,16 A11,11 0 1 0 5,16","M16,9 V23 M9,16 H23"),
            _=>("#516283","M5,10 L16,5 L27,10 V23 L16,28 L5,23 Z","M5,10 L16,16 L27,10 M16,16 V27 M11,8 L22,13")
        };
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        var group=new DrawingGroup();
        using(var dc=group.Open())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(30,brush.Color.R,brush.Color.G,brush.Color.B)),null,new Rect(0,0,32,32),7,7);
            dc.DrawGeometry(brush,null,Geometry.Parse(shape));
            dc.DrawGeometry(null,new Pen(Brushes.White,1.35),Geometry.Parse(lines));
        }
        var result=new DrawingImage(group);
        result.Freeze();
        return symbols[kind]=result;
    }
}

public sealed class ShopPictureConverter : System.Windows.Data.IMultiValueConverter
{
    public object? Convert(object[] values,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>
        values is [ShopOffer offer,ItemPictures icons] ? icons.Get(offer) : null;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture)=>
        throw new NotSupportedException();
}
