using System.Globalization;

namespace DreamAssistant.Core;

// Only an acknowledged explicit selection counts. Reconnecting and refreshing do not.
public static class SaveEntryHistory
{
    private static string Location(string root,GameSaveKey key) =>
        Path.Combine(root,"SaveEntries",QuestReceipt.Scope(key)+".txt");

    public static DateTimeOffset? Last(string root,GameSaveKey key)
    {
        try
        {
            var file=new FileInfo(Location(root,key));
            if(!file.Exists || file.Length>64 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            return DateTimeOffset.TryParseExact(File.ReadAllText(file.FullName),"O",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var stamp) ? stamp : null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return null;}
    }

    public static bool Record(string root,GameSaveKey key,DateTimeOffset stamp)
    {
        var path=Location(root,key);
        var temp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            var directory=Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(directory.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            if(Last(root,key)>=stamp)return true;
            File.WriteAllText(temp,stamp.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture));
            File.Move(temp,path,true);
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
        finally
        {
            try{File.Delete(temp);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
    }
}
