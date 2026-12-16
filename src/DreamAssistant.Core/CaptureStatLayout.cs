using System.Text;

namespace DreamAssistant.Core;

// Use OCR pixel coordinates. Keep adjacent labels and values on the same baseline
// even when the recognizer returns separate lines, without pulling in distant HUD numbers.
public static class CaptureStatLayout
{
    public static string Read(IEnumerable<CaptureWord> words)
    {
        var lines=new List<List<CaptureWord>>();
        foreach(var word in words.Where(w=>w.Height>0 && w.Width>0 && !string.IsNullOrWhiteSpace(w.Text))
            .OrderBy(w=>w.Y+w.Height/2))
        {
            var line=lines.LastOrDefault();
            if(line==null || Math.Abs(word.Y+word.Height/2-line[0].Y-line[0].Height/2)>.38*Math.Min(word.Height,line[0].Height))
                lines.Add(line=[]);
            line.Add(word);
        }
        var result=new StringBuilder();
        foreach(var line in lines)
        {
            CaptureWord? prior=null;
            foreach(var w in line.OrderBy(w=>w.X))
            {
                string text=CaptureDistance.Normalize(w.Text);
                if(text.Length==0)continue;
                if(prior is {} previous)
                {
                    var gap=w.X-previous.X-previous.Width;
                    bool digits=char.IsDigit(result[^1]) && char.IsDigit(text[0]);
                    var height=Math.Min(w.Height,previous.Height);
                    if(gap<-.2*height || digits && gap>.48*height) result.Append('.');
                    else if(gap>2.6*height)result.AppendLine();
                }
                result.Append(text);
                prior=w;
            }
            result.AppendLine();
        }
        return result.ToString();
    }
}
