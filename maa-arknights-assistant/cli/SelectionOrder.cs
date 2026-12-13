// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace AASharp;

/// <summary>Keep option display order separate from the user's selection order.
/// Use from one UI thread. Nothing is selected by default.</summary>
public sealed class SelectionOrder
{
    readonly List<Choice> picked=[];
    public IReadOnlyList<Choice> Options { get; }
    public int Count=>picked.Count;
    public event EventHandler? Changed;

    public SelectionOrder(IEnumerable<string> names)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var options=new List<Choice>();
        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                throw new ArgumentException("Use distinct, non-empty names.",nameof(names));
            options.Add(new Choice(this,name));
        }
        Options=options.AsReadOnly();
    }

    /// <summary>A copy in the order selected. Rechecking appends at the end.</summary>
    public string[] Snapshot()=>picked.Select(c=>c.Name).ToArray();
    public bool Matches(IEnumerable<string> names)=>picked.Select(c=>c.Name).SequenceEqual(names,StringComparer.Ordinal);

    public void Clear()
    {
        if (picked.Count==0) return;
        var changed=picked.ToArray();
        picked.Clear();
        foreach (var choice in changed) choice.SetPosition(0);
        Notify(changed);
    }

    void Select(Choice item,bool selected)
    {
        if (selected)
        {
            picked.Add(item);
            item.SetPosition(picked.Count);
            Notify([item]);
            return;
        }
        int index=item.Position-1;
        var changed=picked.GetRange(index,picked.Count-index);
        picked.RemoveAt(index);
        item.SetPosition(0);
        for (int i=index;i<picked.Count;i++) picked[i].SetPosition(i+1);
        Notify(changed);
    }

    void Notify(IEnumerable<Choice> changed)
    {
        // Update every index before notifying observers so callbacks always
        // see a consistent snapshot, including after removal in the middle.
        Changed?.Invoke(this,EventArgs.Empty);
        foreach (var option in changed) option.Notify();
    }

    public sealed class Choice : INotifyPropertyChanged
    {
        readonly SelectionOrder owner;
        internal Choice(SelectionOrder owner,string name) { this.owner=owner; Name=name; }
        public string Name { get; }
        public int Position { get; private set; }
        public string Caption=>Position==0 ? Name : $"{Position} · {Name}";
        public bool Selected
        {
            get=>Position!=0;
            set
            {
                if (value==Selected) return;
                owner.Select(this,value);
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetPosition(int index)=>Position=index;
        internal void Notify()=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
    }
}
