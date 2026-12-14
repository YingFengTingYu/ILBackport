using System;
using System.IO;
using WindEngine.Fonts;

namespace WindEditor
{
    public static class Assets
    {
        public static Editor Create()
        {
#if WP7 && CONTENT
            return new Editor(null, FontStyleReader.Parse, lowMemory: true,
                archive: Microsoft.Xna.Framework.TitleContainer.OpenStream("Game.content"));
#elif WP7
            return new Editor(Microsoft.Xna.Framework.TitleContainer.OpenStream, FontStyleReader.Parse, lowMemory: true);
#elif LEGACY
            return new Editor(null, FontStyleReader.Parse, lowMemory: true);
#else
            return new Editor(null, FontStyleDefinition.Parse);
#endif
        }
    }
}
