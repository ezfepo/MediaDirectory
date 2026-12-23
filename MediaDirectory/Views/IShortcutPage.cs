namespace MediaDirectory;

/// <summary>What a section does with the window's shortcuts: Ctrl+F, F5 and Esc.</summary>
internal interface IShortcutPage
{
    /// <summary>Ctrl+F: puts the cursor in the page's search box or folder box.</summary>
    void FocusFind();

    /// <summary>F5: reads again (Look again); false when the page has nothing to read again.</summary>
    bool ReadAgain();

    /// <summary>Esc: cancels what the page is running; false when nothing runs, so Esc does what it usually does.</summary>
    bool CancelRunning();
}
