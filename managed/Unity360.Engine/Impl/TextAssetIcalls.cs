using System;
using UnityEngine;

namespace Unity360.Engine
{
    public static partial class Icalls
    {
        // TextAsset contents are m_Script: raw bytes (converter v2 writes them
        // as bytes; older data has a string with the same UTF-8 bytes). Unity
        // decodes `text` as UTF-8 and keeps a BOM character if present. Bytes of 1 MB or more stay in the file (the
        // object's CHIX hole: the game's Spine skeletons, up to 20 MB): asked for, they are read whole here, noted
        // in Blobs as values read from the file are; Blobs.LocateText finds them without reading them.
        static byte[] TextAssetBytes(TextAsset self)
        {
            var v = Tree.Get(AssetSource(self)?.Tree, "m_Script");
            switch (v)
            {
                case byte[] b: return b;
                case string s: return System.Text.Encoding.UTF8.GetBytes(s);
                case ChobBlob blob when blob.Raw:
                {
                    var whole = blob.Read();
                    Blobs.Note(whole, blob.Path, blob.Offset);
                    return whole;
                }
            }
            return null;
        }

        /// <summary>Where a TextAsset's bytes lie in their file when they were left there (a hole), unread.</summary>
        internal static bool TextAssetFile(TextAsset self, out string path, out long offset, out int count)
        {
            if (Tree.Get(AssetSource(self)?.Tree, "m_Script") is ChobBlob blob && blob.Raw && blob.Path != null)
            {
                path = blob.Path; offset = blob.Offset; count = blob.Count;
                return true;
            }
            path = null; offset = 0; count = 0;
            return false;
        }



        // new TextAsset() from script: a run-time asset with no contents.
    }
}
