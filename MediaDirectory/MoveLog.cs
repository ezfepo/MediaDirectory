using System.Text;

namespace MediaDirectory;

/// <summary>
/// The log of files that are moved: the only record of where each came from. Each row reaches the file whole or not at all,
/// so a move whose row failed can be undone without the log claiming it.
/// </summary>
internal static class MoveLog
{
    /// <summary>
    /// Opens a log for appending, writing its header when it is new. When it cannot be written (open in Excel, for instance)
    /// an <see cref="IOException"/> says so, starting with <paramref name="nothing"/> ("Nothing was moved").
    /// </summary>
    public static StreamWriter Open(string path, string header, string nothing)
    {
        StreamWriter? writer = null;
        try
        {
            bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
            // Unbuffered: a row that fails is not kept in memory to be written later, after its file was moved back.
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
            // A buffer far longer than any row: each row reaches the file in one write, never half of it.
            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isNew), bufferSize: 65536);
            if (isNew)
            {
                writer.WriteLine(header);
                writer.Flush();
            }

            return writer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (writer is not null)
            {
                Discard(writer); // not left open until the garbage collector finds it
            }

            throw new IOException($"{nothing}: {Path.GetFileName(path)} cannot be written (is it open in another program?).", ex);
        }
    }

    /// <summary>Closes the log's file without flushing the writer, so a half-written row is dropped.</summary>
    public static void Discard(StreamWriter log)
    {
        try
        {
            log.BaseStream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Writes the row of a file just moved from <paramref name="source"/> to <paramref name="destination"/>. When it cannot be
    /// written the file goes back, the log is closed and an <see cref="IOException"/> says where the file is.
    /// </summary>
    public static void WriteOrUndo(StreamWriter log, string row, string source, string destination, string logName)
    {
        try
        {
            log.WriteLine(row);
            log.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Closed without writing what is left of the row: if the error passes, the log must not claim this move.
            Discard(log);
            try
            {
                File.Move(destination, source); // back where it was, so no move goes unrecorded
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not write {logName}, and {source} could not be moved back: it is at {destination}.", ex);
            }

            throw new IOException($"Could not write {logName}; {source} was left where it was.", ex);
        }
    }
}
