namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// The base of a formula's named inputs, for <see cref="SymbolicFormula.Compile{TInputs}"/>: a host names its
    /// per-element values as properties over numbered slots, which its kernels fill in the same order.
    /// </summary>
    /// <example>
    /// <code>
    /// public sealed class Sample : SymbolicInputs
    /// {
    ///     public SymbolicFloat3 Position => new SymbolicFloat3(Input(0), Input(1), Input(2));
    ///     public SymbolicFloat Depth => Input(3);
    /// }
    ///
    /// using var amount = SymbolicFormula.Compile&lt;Sample&gt;(sample => Length(sample.Position) / sample.Depth);
    /// </code>
    /// </example>
    public abstract class SymbolicInputs
    {
        /// <summary>Input <paramref name="slot"/>, from 0 to <see cref="SymbolicFormula.MaxInputs"/> - 1.</summary>
        protected static SymbolicFloat Input(int slot) => Recording.Active.Input(slot);
    }
}
