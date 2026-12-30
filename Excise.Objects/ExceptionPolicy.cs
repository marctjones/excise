namespace Excise.Objects;

/// <summary>
/// The one filter for a broad <c>catch</c> (#2365): which exceptions a
/// recovery, fallback or best-effort path may handle, and which must always
/// propagate. Write <c>catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))</c>
/// instead of a bare <c>catch</c> or an <c>is not OutOfMemoryException</c> filter.
/// </summary>
internal static class ExceptionPolicy
{
    /// <summary>
    /// False for the exceptions no catch may turn into an ordinary result:
    /// <list type="bullet">
    ///   <item><see cref="OutOfMemoryException"/> (#1679: a swallowed one became a
    ///     blank image and exit 0);</item>
    ///   <item><see cref="OperationCanceledException"/>: the caller asked to stop,
    ///     and a catch that swallows it makes the work carry on, or report a
    ///     partial result as a complete one;</item>
    ///   <item><see cref="InsufficientExecutionStackException"/>: the guard that
    ///     stands in for a <see cref="StackOverflowException"/>, which cannot be
    ///     caught;</item>
    ///   <item><see cref="ThreadInterruptedException"/> and
    ///     <see cref="AccessViolationException"/>.</item>
    /// </list>
    /// </summary>
    internal static bool IsRecoverable(Exception ex)
        => ex is not (OutOfMemoryException
            or OperationCanceledException
            or InsufficientExecutionStackException
            or StackOverflowException
            or ThreadInterruptedException
            or AccessViolationException);
}
