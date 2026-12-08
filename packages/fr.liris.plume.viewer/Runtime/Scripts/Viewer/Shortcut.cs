using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>Keys running a command of the viewer, listed by Help > Keyboard Shortcuts as they are declared.
    /// </summary>
    internal sealed class Shortcut
    {
        /// <summary>The keys as shown, e.g. "Ctrl+O".</summary>
        public readonly string Keys;

        public readonly string Description;

        private readonly Func<KeyDownEvent, bool> _matches;
        private readonly Action<KeyDownEvent> _run;

        public Shortcut(string keys, string description, Func<KeyDownEvent, bool> matches, Action<KeyDownEvent> run)
        {
            Keys = keys;
            Description = description;
            _matches = matches;
            _run = run;
        }

        /// <summary>Runs the first of <paramref name="shortcuts"/> that the keys pressed match, if any, which then
        /// stops the event.</summary>
        public static void Run(IEnumerable<Shortcut> shortcuts, KeyDownEvent evt)
        {
            if (shortcuts.FirstOrDefault(shortcut => shortcut._matches(evt)) is not { } matched)
                return;

            matched._run(evt);
            evt.StopPropagation();
        }
    }
}
