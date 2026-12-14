using System;
using System.IO;
using WindEngine.Fonts;

namespace WindEditor
{
    public static class Assets
    {
        public static Editor Create()
        {
#if WP7
            return new Editor(Microsoft.Xna.Framework.TitleContainer.OpenStream, FontStyleReader.Parse, preferResidentStorage: true);
#elif LEGACY
            return new Editor(null, FontStyleReader.Parse, preferResidentStorage: true);
#else
            return new Editor(null, FontStyleDefinition.Parse);
#endif
        }
    }
}
