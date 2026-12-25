using System.IO;
using System.Xml;
using System.Xml.Linq;
namespace SmartRAM;
public static class PowerShellOutput
{
    // Windows PowerShell can write serialised progress records to stderr with exit 0.
    // Accept only a complete CLIXML document with exclusively progress top-level records.
    // Any actual errors, warnings, mixed text or malformed XML still block the operation.
    public static bool IsProgressOnly(string stderr)
    {
        if(string.IsNullOrWhiteSpace(stderr))return true;
        string s=stderr.Trim();const string marker="#< CLIXML";
        if(!s.StartsWith(marker,StringComparison.Ordinal))return false;
        try{
            using var input=new StringReader(s[marker.Length..].Trim());
            using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024});
            var doc=XDocument.Load(reader);XNamespace ns="http://schemas.microsoft.com/powershell/2004/04";
            return doc.Root?.Name==ns+"Objs"&&doc.Root.Elements().Any()&&doc.Root.Elements().All(e=>e.Name==ns+"Obj"&&(string?)e.Attribute("S")=="progress")&&doc.Root.Nodes().All(n=>n is XElement||n is XText t&&string.IsNullOrWhiteSpace(t.Value));
        }catch(XmlException){return false;}catch(InvalidOperationException){return false;}
    }
}
