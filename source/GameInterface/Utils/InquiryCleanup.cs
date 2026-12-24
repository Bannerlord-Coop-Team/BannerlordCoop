using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;

namespace GameInterface.Utils;

/// <summary>
/// Closes popups whose answer no longer matters, on screen and in the queue. Call it from a prefix on GauntletQueryManager.OnLateTick.
/// </summary>
internal static class InquiryCleanup
{
    // A more urgent popup puts the one on screen back in the queue, so both places are checked
    public static void Close(object active, ref Queue<Tuple<Type, object, bool, bool>> queue, Func<object, bool> isOver)
    {
        if (queue.Any(item => isOver(item.Item2)))
        {
            queue = new Queue<Tuple<Type, object, bool, bool>>(queue.Where(item => !isOver(item.Item2)));
        }

        if (isOver(active))
        {
            InformationManager.HideInquiry();
        }
    }
}
