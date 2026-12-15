using System;
using System.IO;
using System.Xml;

static class XmlProbe
{
    static void Read(string xml)
    {
        var settings = new XmlReaderSettings
        {
#if IGNORE
            DtdProcessing = DtdProcessing.Ignore,
#else
            DtdProcessing = DtdProcessing.Prohibit,
#endif
            XmlResolver = null
        };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        while (reader.Read()) { }
    }

    public static int Main()
    {
        Read("<svg/>");
        try { Read("<!DOCTYPE svg [<!ENTITY a 'x'>]><svg>&a;</svg>"); }
        catch (XmlException) { return Environment.Version.Major == 2 ? 0 : 2; }
        return 1;
    }
}
