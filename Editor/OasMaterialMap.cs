using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Persistent map: original (source) material -> generated OAS material asset.
    /// Must live in its own file matching the class name so Unity can serialize it as a ScriptableObject asset.
    /// </summary>
    internal sealed class OasMaterialMap : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public Material source;
            public Material generated;
        }

        public List<Entry> entries = new List<Entry>();

        public Entry Find(Material src)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] != null && entries[i].source == src)
                {
                    return entries[i];
                }
            }
            return null;
        }
    }
}
