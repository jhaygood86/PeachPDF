using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>The standard's ASCII case folding: only the letters A to Z change (a name with other letters in it, such as <c>CØLØR</c>, keeps them).</summary>
internal static class Ascii
{
    /// <summary>The name with its ASCII capital letters made lower case.</summary>
    /// <param name="name">the name</param>
    /// <returns>the folded name (the same string when it has no capitals)</returns>
    public static string ToLower(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] is >= 'A' and <= 'Z')
            {
                return string.Create(name.Length, name, static (span, source) =>
                {
                    for (var j = 0; j < source.Length; j++)
                        span[j] = source[j] is >= 'A' and <= 'Z' ? (char)(source[j] + 32) : source[j];
                });
            }
        }

        return name;
    }

    /// <summary>The name with its ASCII small letters made capitals.</summary>
    /// <param name="name">the name</param>
    /// <returns>the folded name</returns>
    public static string ToUpper(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] is >= 'a' and <= 'z')
            {
                return string.Create(name.Length, name, static (span, source) =>
                {
                    for (var j = 0; j < source.Length; j++)
                        span[j] = source[j] is >= 'a' and <= 'z' ? (char)(source[j] - 32) : source[j];
                });
            }
        }

        return name;
    }
}
