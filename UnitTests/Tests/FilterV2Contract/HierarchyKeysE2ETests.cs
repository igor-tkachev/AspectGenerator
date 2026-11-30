using System;
using System.Collections.Generic;
using System.Linq;

using AspectGenerator.FilterV2;
using AspectGenerator.Tests.FilterV2Contract;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests
{
	/// <summary>
	/// <c>inherits:</c> through the generator, in both its forms. What depends on a key's name goes through
	/// <see cref="HierarchyKeys"/>.
	/// </summary>
	public partial class CompilerTests
	{
		const string HierarchySource =
			"""
			namespace AspectGenerator.Tests.GeneratorDriver
			{
				interface IHandler<T> { void Handle(T command); }
				interface IEntity { }
				interface IRun { void Run(); }

				class Base
				{
					public virtual void Save() { }
					public virtual void Load() { }
				}

				class Derived : Base, IEntity
				{
					public override void Save() { }
				}

				class OrderHandler : IHandler<string>
				{
					public void Handle(string command) { }
					public void Other() { }
				}

				abstract class HandlerBase<T> : IHandler<T>
				{
					public abstract void Handle(T command);
				}

				class IntHandler : HandlerBase<int>
				{
					public override void Handle(int command) { }
				}

				// Plan.Run is what implements IRun for Job; Plan itself does not implement IRun.
				class Plan
				{
					public void Run() { }
				}

				class Job : Plan, IRun { }

				static class Calls
				{
					public static void Run(Derived derived, OrderHandler concrete, IntHandler ints, Job job, IHandler<string> handler)
					{
						derived.Save();
						derived.Load();
						concrete.Handle("x");
						concrete.Other();
						ints.Handle(1);
						job.Run();
						handler.Handle("x");
					}
				}
			}
			""";

		static readonly string[] HierarchyCalls = ["derived.Save()", "derived.Load()", "concrete.Handle(\"x\")", "concrete.Other()", "ints.Handle(1)", "job.Run()", "handler.Handle(\"x\")"];

		/// <summary>The calls of <see cref="HierarchySource"/> that the assembly filter selects, in the order of <see cref="HierarchyCalls"/>.</summary>
		static string HierarchySelected(string filter, out string diagnostics)
		{
			var result = RunSelection("[assembly: AspectGenerator.Tests.GeneratorDriver.Log(TargetFilter = \"" + filter + "\")]\n" + HierarchySource);

			diagnostics = DescribeDiagnostics(result);

			return string.Join(", ", HierarchyCalls.Where(c => CountIntercepted(result, c) > 0));
		}

		static void AssertHierarchy(string filter, params string[] expected)
		{
			var selected = HierarchySelected(filter, out var diagnostics);

			Assert.AreEqual(string.Join(", ", expected), selected, filter + Environment.NewLine + diagnostics);
		}

		[TestMethod]
		public void InheritsSelectsByTheContainingTypeOfTheBoundMethodTest()
		{
			// The class, its bases, the interfaces: the type of the bound method (a base method is the base's).
			AssertHierarchy(HierarchyKeys.InheritsFilter("Base"),       "derived.Save()", "derived.Load()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("Derived"),    "derived.Save()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("IEntity"),    "derived.Save()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("IHandler<*>"), "concrete.Handle(\"x\")", "concrete.Other()", "ints.Handle(1)", "handler.Handle(\"x\")");
			AssertHierarchy(HierarchyKeys.InheritsFilter("IHandler<int>"), "ints.Handle(1)");
			AssertHierarchy(HierarchyKeys.InheritsFilter("HandlerBase<*>"), "ints.Handle(1)");
			AssertHierarchy(HierarchyKeys.InheritsFilter("IRun"));
		}

		[TestMethod]
		public void InheritsWithAMethodPathSelectsTheMethodsThatImplementOrOverrideItTest()
		{
			AssertHierarchy(HierarchyKeys.InheritsFilter("IHandler<*>.Handle"), "concrete.Handle(\"x\")", "ints.Handle(1)", "handler.Handle(\"x\")");
			AssertHierarchy(HierarchyKeys.InheritsFilter("IHandler<string>.Handle"), "concrete.Handle(\"x\")", "handler.Handle(\"x\")");

			// The base method that only a derived type uses to implement an interface does not count for the interface.
			AssertHierarchy(HierarchyKeys.InheritsFilter("IRun.Run"));

			// The method itself counts.
			AssertHierarchy(HierarchyKeys.InheritsFilter("OrderHandler.Other"), "concrete.Other()");

			// An override, and with the word the overrides alone.
			AssertHierarchy(HierarchyKeys.InheritsFilter("Base.Save"), "derived.Save()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("Base.Load"), "derived.Load()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("Base.{Save,Load} and override"), "derived.Save()");
			AssertHierarchy(HierarchyKeys.InheritsFilter("HandlerBase<*>.Handle and override"), "ints.Handle(1)");
		}

		[TestMethod]
		public void BothFormsAreOnePropertyInTheCascadeTest()
		{
			var result = RunSelection(
				"""
				[assembly: AspectGenerator.Tests.GeneratorDriver.Log(TargetFilter = "inherits: IRun.Run")]

				namespace AspectGenerator.Tests.GeneratorDriver
				{
					interface IRun { void Run(); }

					class A : IRun
					{
						public void Run() { }
						public void Other() { }
					}

					// The type's `inherits:` with a type replaces the assembly's with a method path.
					[Log(TargetFilter = "inherits: C")]
					class C
					{
						public void Run() { }
						public void Do() { }
					}

					// Kept beside it with a reference.
					[Log(TargetFilter = "assembly.inherits and inherits: D")]
					class D : IRun
					{
						public void Run() { }
						public void Do() { }
					}

					// `any` lifts both forms.
					[Log(TargetFilter = "inherits: any")]
					class E
					{
						public void Do() { }
					}

					static class Calls
					{
						public static void Go(A a, C c, D d, E e)
						{
							a.Run();
							a.Other();
							c.Run();
							c.Do();
							d.Run();
							d.Do();
							e.Do();
						}
					}
				}
				""");

			var calls    = new[] { "a.Run()", "a.Other()", "c.Run()", "c.Do()", "d.Run()", "d.Do()", "e.Do()" };
			var selected = string.Join(", ", calls.Where(c => CountIntercepted(result, c) > 0));

			Assert.AreEqual("a.Run(), c.Run(), c.Do(), d.Run(), e.Do()", selected, DescribeDiagnostics(result));
		}

		[TestMethod]
		public void TheMergedKeysAreErrorsTest()
		{
			foreach (var key in new[] { HierarchyKeys.Implements, HierarchyKeys.Overrides })
			{
				var selected = HierarchySelected(key + ": Base.Save", out var diagnostics);

				Assert.AreEqual("", selected, diagnostics);
				StringAssert.Contains(diagnostics, AspectDiagnosticID.FilterUnknownKeyOrWord);
				StringAssert.Contains(diagnostics, "'inherits: Base.Save");
			}
		}
	}
}
