using System;
using System.Linq;
using NUnit.Framework;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace Liris.SymbolicFormulas.Tests
{
    public class SymbolicFormulaTests
    {
        private static int RegisterCount(SymbolicFormula formula) => formula.Instructions
            .SelectMany(instruction => new[] { instruction.Destination, instruction.A, instruction.B })
            .Where(operand => operand < Instruction.RegisterCount)
            .DefaultIfEmpty()
            .Max() + 1;

        [Test]
        public void AGaussianCompilesToFiveInstructionsInTwoRegisters()
        {
            var formula = SymbolicFormula.Compile(d => 0.0111f * Exp(-0.5f * (d * 3) * (d * 3)));

            Assert.AreEqual(5, formula.Instructions.Length, "d * 3 written twice is computed once.");
            Assert.AreEqual(2, RegisterCount(formula));
            CollectionAssert.AreEquivalent(new[] { 3, -0.5f, 0.0111f }, formula.Constants);
            Assert.AreEqual(0.0111 * Math.Exp(-0.5 * 1.5 * 1.5), formula.Evaluate(0.5f), 1e-8);
        }

        [Test]
        public void ASubExpressionWrittenTwiceIsComputedOnce()
        {
            var formula = SymbolicFormula.Compile(x => x * x + x * x);

            Assert.AreEqual(2, formula.Instructions.Length);
            Assert.AreEqual(18, formula.Evaluate(3));
        }

        [Test]
        public void CapturedValuesAreReadOnceAsConstants()
        {
            var weight = 2.5f;
            var formula = SymbolicFormula.Compile(x => weight * x + weight);
            weight = 100;

            CollectionAssert.AreEqual(new[] { 2.5f }, formula.Constants, "The same constant twice is stored once.");
            Assert.AreEqual(12.5f, formula.Evaluate(4), "The weight when the formula was compiled.");
            Assert.AreEqual(float.NegativeInfinity, SymbolicFormula.Compile(x => 0f * x + x / -0f).Evaluate(1),
                "0 and -0 are two constants.");
        }

        [Test]
        public void FormulasTakeUpToFourInputs()
        {
            Assert.AreEqual(1234, SymbolicFormula.Compile((x, y, z, w) => 1000 * x + 100 * y + 10 * z + w)
                .Evaluate(1, 2, 3, 4));
            Assert.AreEqual(5, SymbolicFormula.Compile((x, y, z) => x * y - z).Evaluate(2, 3, 1));
            var second = SymbolicFormula.Compile((x, y) => y);
            Assert.AreEqual(1, second.Instructions.Length, "The result is copied to register 0.");
            Assert.AreEqual(2, second.Evaluate(1, 2));
            Assert.Throws<ArgumentException>(() => second.Evaluate(1), "Too few inputs.");
            Assert.Throws<ArgumentException>(() => second.Evaluate(1, 2, 3), "Too many inputs.");
        }

        [Test]
        public void AnInputOrAConstantNeedsAtMostACopy()
        {
            var identity = SymbolicFormula.Compile(x => x);
            var constant = SymbolicFormula.Compile(x => 7);

            Assert.AreEqual(0, identity.Instructions.Length);
            Assert.AreEqual(3, identity.Evaluate(3));
            Assert.AreEqual(1, constant.Instructions.Length);
            Assert.AreEqual(7, constant.Evaluate(3));
        }

        [Test]
        public void WhatTheResultDoesNotUseIsNotComputed()
        {
            var formula = SymbolicFormula.Compile(x =>
            {
                var unused = Exp(x);
                return x + 1;
            });

            Assert.AreEqual(1, formula.Instructions.Length);
            Assert.AreEqual(4, formula.Evaluate(3));
        }

        [Test]
        public void SelectEvaluatesInItsConditionsRegister()
        {
            var formula = SymbolicFormula.Compile(d => Select(d < 0.25f, 2, 0));

            Assert.AreEqual(2, formula.Instructions.Length, "No copy of the condition.");
            Assert.AreEqual(2, formula.Evaluate(0));
            Assert.AreEqual(0, formula.Evaluate(1));
        }

        [Test]
        public void FormulasBeyondTheLimitsDoNotCompile()
        {
            Assert.DoesNotThrow(() => SymbolicFormula.Compile(x => Sines(x, 64)));
            Assert.AreEqual("The formula is too long: 65 operations, at most 64. Simplify it.",
                Assert.Throws<ArgumentException>(() => SymbolicFormula.Compile(x => Sines(x, 65))).Message);
            Assert.DoesNotThrow(() => SymbolicFormula.Compile(x => SumOfMultiples(x, 31)));
            Assert.AreEqual("The formula keeps too many values at once: 33, at most 32. Simplify it.",
                Assert.Throws<ArgumentException>(() => SymbolicFormula.Compile(x => SumOfMultiples(x, 32))).Message);
        }

        private static SymbolicFloat Sines(SymbolicFloat x, int count)
        {
            for (var i = 0; i < count; i++) x = Sin(x);
            return x;
        }

        // x and its multiples are all kept until the sum, which ends by adding x again.
        private static SymbolicFloat SumOfMultiples(SymbolicFloat x, int count) => Enumerable.Range(2, count)
            .Select(factor => x * factor).ToList()
            .Aggregate((sum, multiple) => sum + multiple) + x;

        [Test]
        public void SymbolicValuesOnlyExistInsideTheirFormula()
        {
            Assert.Throws<InvalidOperationException>(() => _ = (SymbolicFloat)1, "No formula is being compiled.");
            SymbolicFloat leaked = default;
            SymbolicFormula.Compile(x => leaked = x);
            AssertFailsWhileRead<InvalidOperationException>(() => SymbolicFormula.Compile(x => x + leaked));
            AssertFailsWhileRead<InvalidOperationException>(() =>
                SymbolicFormula.Compile(x => x + default(SymbolicFloat)));
        }

        [Test]
        public void AFormulaThatThrowsFailsWhileBeingRead()
        {
            var exception = AssertFailsWhileRead<DivideByZeroException>(() =>
                SymbolicFormula.Compile(x => x + 1 / int.Parse("0")));

            Assert.AreEqual("The formula failed while being read: " + exception.InnerException.Message,
                exception.Message);
        }

        private static ArgumentException AssertFailsWhileRead<TInner>(TestDelegate compile) where TInner : Exception
        {
            var exception = Assert.Throws<ArgumentException>(compile);
            StringAssert.StartsWith("The formula failed while being read: ", exception.Message);
            Assert.IsInstanceOf<TInner>(exception.InnerException);
            return exception;
        }

        [Test]
        public void PowIsMathPowForPositiveBases()
        {
            var formula = SymbolicFormula.Compile((x, y) => Pow(x, y));

            foreach (var x in new[] { 0.25f, 1, 2, 10 })
            foreach (var y in new[] { -3, -0.5f, 0, 0.5f, 2, 10 })
                Assert.AreEqual(Math.Pow(x, y), formula.Evaluate(x, y), 1e-5 * Math.Max(1, Math.Pow(x, y)),
                    $"Pow({x}, {y})");
        }

        [Test]
        public void TheInterpreterComputesAsCSharp([ValueSource(typeof(FormulaCase), nameof(FormulaCase.All))]
            FormulaCase formulaCase)
        {
            var formula = SymbolicFormula.Compile(formulaCase.Formula);

            foreach (var x in FormulaCase.Inputs)
            foreach (var y in FormulaCase.Inputs)
            {
                var expected = formulaCase.Expected(x, y);
                var actual = formula.Evaluate(x, y);
                // Up to an ulp, as Mono may keep a C# expression's intermediate results in double.
                Assert.IsTrue(FormulaCase.AreClose(expected, actual, 1e-6f), $"({x}, {y}): {actual}, not {expected}");
            }
        }
    }
}
