using System.Security.Cryptography;

namespace DreamAssistant.Core;

// Bounded BGRA crops only. No source path, control settings or arbitrary input commands.
public sealed class CaptureRouteStore(string root,CaptureSpecies target)
{
    private const int Version=1;
    private string Location(bool create=false)
    {
        if(!target.CanFight || CaptureSpecies.Find(target.Name,true)!=target)
            throw new ArgumentException("此坐骑没有密道路线。");
        var directory=new DirectoryInfo(Path.Combine(root,"CaptureRoutes"));
        if(create)directory.Create();
        if(directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        var file=new FileInfo(Path.Combine(directory.FullName,target.ToolId+".route"));
        if(file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        return file.FullName;
    }

    public void Save(IReadOnlyList<RouteStep> steps)
    {
        _=new CaptureRoute(target,steps,false);
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write(Version);
        writer.Write(target.ToolId);
        writer.Write(steps.Count);
        foreach(var step in steps)
        {
            writer.Write((byte)step.Task);
            writer.Write((byte)step.Mark.Width);
            writer.Write((byte)step.Mark.Height);
            writer.Write(step.Mark.CopyPixels());
        }
        writer.Write(SHA256.HashData(buffer.ToArray()));
        var path=Location(true);
        var temp=path+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,buffer.ToArray());
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    public void Forget()
    {
        var path=Location();
        if(Directory.Exists(Path.GetDirectoryName(path)))File.Delete(path);
    }

    public RouteStep[] Load()
    {
        var path=Location();
        if(!File.Exists(path))return [];
        using var file=File.OpenRead(path);
        if(file.Length is <44 or >1920080)throw new InvalidDataException();
        var data=new byte[(int)file.Length-32];
        file.ReadExactly(data);
        var digest=new byte[32];
        file.ReadExactly(digest);
        if(!SHA256.HashData(data).SequenceEqual(digest))throw new InvalidDataException();
        using var reader=new BinaryReader(new MemoryStream(data));
        if(reader.ReadInt32()!=Version || reader.ReadUInt32()!=target.ToolId)throw new InvalidDataException();
        var count=reader.ReadInt32();
        if(count is <1 or >12)throw new InvalidDataException();
        var steps=new RouteStep[count];
        for(int i=0;i<count;i++)
        {
            var task=(RouteTask)reader.ReadByte();
            int w=reader.ReadByte(),h=reader.ReadByte();
            var label=task switch
            {
                RouteTask.Strike=>"普攻 J",RouteTask.Door=>"进门 W",RouteTask.Ice=>"破冰 J",RouteTask.Waypoint=>"路标",RouteTask.Interior=>"门内路标",
                _=>throw new InvalidDataException()
            };
            steps[i]=new(task,new(reader.ReadBytes(w*h*4),w,h),label);
        }
        if(reader.BaseStream.Position!=data.Length)throw new InvalidDataException();
        _=new CaptureRoute(target,steps,false);
        return steps;
    }
}
