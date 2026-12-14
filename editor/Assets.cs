using System;
using WindEngine.Fonts;
using WindEngine.Resources;

namespace WindEditor
{
    public static class Assets
    {
#if LEGACY
        const bool LowMemory = true;
        static readonly Func<string,FontStyleDefinition> Parse = FontStyleReader.Parse;
#else
        const bool LowMemory = false;
        static readonly Func<string,FontStyleDefinition> Parse = FontStyleDefinition.Parse;
#endif
        public static ResourceManager OpenResources()
        {
#if WP7 && CONTENT
            var manager = ResourceManager.FromArchive(Microsoft.Xna.Framework.TitleContainer.OpenStream("Game.content"));
#elif WP7
            var manager = new ResourceManager(Microsoft.Xna.Framework.TitleContainer.OpenStream);
#else
            var manager = new ResourceManager();
#endif
            try
            {
                Editor.Register(manager, Parse, LowMemory);
                return manager;
            }
            catch { manager.Dispose(); throw; }
        }

        public static Editor Create() => new Editor(OpenResources(), LowMemory);
    }
}
