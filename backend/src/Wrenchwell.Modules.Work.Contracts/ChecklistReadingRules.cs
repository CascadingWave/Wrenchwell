namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>Run 13b R3 (HR20, HCF-44): the pure rules of a number reading on a checklist step.</summary>
public static class ChecklistReadingRules
{
    /// <summary>The recorder's code when a reading outside its limit has no note on a step that asks for one (422, nothing stored).</summary>
    public const string NoteRequiredOnRange = "note_required_on_range";

    /// <summary>True exactly when the step requires a note on range, the reading is outside its limit, and the note is null, empty or whitespace.</summary>
    public static bool NoteMissing(bool noteRequiredOnRange, bool outOfRange, string? note) => noteRequiredOnRange && outOfRange && string.IsNullOrWhiteSpace(note);
}
