using System.Runtime.ExceptionServices;

namespace OpenSix.Core;

/// <summary>Work that several processors do together.</summary>
static class SharedWork
{
    /// <summary>Does it; an error in it comes out as it is and not wrapped, so that it is told like any other.</summary>
    public static void Run(Action work)
    {
        try
        {
            work();
        }
        catch (AggregateException errors)
        {
            ExceptionDispatchInfo.Throw(errors.Flatten().InnerExceptions[0]);
        }
    }
}
