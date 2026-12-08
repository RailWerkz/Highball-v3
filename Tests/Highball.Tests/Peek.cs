using System.Reflection;

namespace Highball.Tests;

/// What a screen keeps to itself, read by name: for a test to see what the game's doing without the game giving it a way to (and, rarely,
/// set: Set).
internal static class Peek
{
    public static T Field<T>(object owner, string name)
    {
        var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    ?? throw new MissingFieldException(owner.GetType().Name, name);
        return (T)field.GetValue(owner)!;
    }

    /// A field set by name: only for what a player does with the mouse that can't be fed to the game as input (a right-button drag,
    /// read from the window's raw mouse motion).
    public static void Set(object owner, string name, object value)
    {
        var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    ?? throw new MissingFieldException(owner.GetType().Name, name);
        field.SetValue(owner, value);
    }
}
