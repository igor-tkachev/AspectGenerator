using System;
using System.Collections.Generic;
using System.Linq;

using AspectGenerator.Cascade;
using AspectGenerator.FilterV2;
using AspectGenerator.TargetFilterBinding;
using AspectGenerator.Tests.TargetFilterBinding;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests.FilterV2Contract
{
	/// <summary>
	/// The name of the hierarchy key and of the keys it took the place of, in one place: every expectation that depends
	/// on a name is written through these, and a change of a name is a change here.
	/// </summary>
	static class HierarchyKeys
	{
		public const string Inherits   = "inherits";
		public const string Implements = "implements";
		public const string Overrides  = "overrides";

		public static string InheritsFilter(string pattern)
		{
			return Inherits + ": " + pattern;
		}
	}

	/// <summary>
	/// <c>inherits:</c> at the level of a block, in both its forms. The facts of the real symbols come from a
	/// compilation; the row lists say what each form matches and what it does not: the base method that only a derived
	/// type uses to implement an interface does not count for the interface. The rows of <c>TypeRelationTests</c> hold the
	/// other cases (a type over a class, a chain and an interface; a method path over an interface member, an override
	/// chain, a constructed call and the method itself).
	/// </summary>
	[TestClass]
	public class HierarchyKeysTests
	{
		const Tri T = Tri.True;
		const Tri F = Tri.False;

		const string Source =
			"""
			namespace Hier
			{
				public interface IRun  { void Run(); }
				public interface IPing { void Ping(); }

				public class Plan
				{
					public void Run() { }
					public virtual void Ping() { }
				}

				// Plan.Run is what implements IRun for Job; Plan itself does not implement IRun.
				public class Job : Plan, IRun { }

				public class Pinger : Plan, IPing
				{
					public override void Ping() { }
				}

				public class Both : IRun
				{
					public void Run() { }
				}

				public class Locator
				{
					public void GetService() { }
				}

				public static class Calls
				{
					public static void Go(Job job, Plan plan, Both both, Pinger pinger, Locator locator)
					{
						job.Run();
						plan.Run();
						both.Run();
						pinger.Ping();
						plan.Ping();
						locator.GetService();
					}
				}
			}
			""";

		static readonly Lazy<ProbeCompilation> _probe = new(() => new ProbeCompilation(Source));

		static void Check(IEnumerable<(string Filter, string Call, Tri Expected)> rows)
		{
			var failures = new List<string>();

			foreach (var (filter, call, expected) in rows)
			{
				var actual = FilterProbe.Answer(filter, _probe.Value.Call(call), MatchPhase.Call);

				if (actual != expected)
					failures.Add($"'{filter}' on {call}: {actual}, expected {expected}");
			}

			Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
		}

		[TestMethod]
		public void ABaseMethodThatOnlyADerivedTypeUsesToImplementDoesNotCountTest()
		{
			// Plan.Run is the bound method, and Plan does not implement IRun.
			Check(
			[
				(HierarchyKeys.InheritsFilter("IRun.Run"), "job.Run()",     F),
				(HierarchyKeys.InheritsFilter("IRun.Run"), "plan.Run()",    F),
				(HierarchyKeys.InheritsFilter("IRun.Run"), "both.Run()",    T),
				(HierarchyKeys.InheritsFilter("IRun"),     "job.Run()",     F),
				(HierarchyKeys.InheritsFilter("IRun"),     "both.Run()",    T),
				(HierarchyKeys.InheritsFilter("Plan"),     "job.Run()",     T),

				// An override implements through its own declaring type; the base method it replaces does not.
				(HierarchyKeys.InheritsFilter("IPing.Ping"), "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("IPing.Ping"), "plan.Ping()",   F),
				(HierarchyKeys.InheritsFilter("IPing"),      "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("IPing"),      "plan.Ping()",   F),
			]);
		}

		[TestMethod]
		public void AMethodPathTakesTheMethodItsOverridesAndItsImplementationsTest()
		{
			Check(
			[
				(HierarchyKeys.InheritsFilter("Plan.Ping"),                  "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("Plan.Ping"),                  "plan.Ping()",   T),
				(HierarchyKeys.InheritsFilter("Plan.Run"),                   "job.Run()",     T),
				(HierarchyKeys.InheritsFilter("Plan.Run"),                   "both.Run()",    F),
				(HierarchyKeys.InheritsFilter("IPing.Ping"),                 "pinger.Ping()", T),

				// With the word: the overrides alone, not the body they override.
				(HierarchyKeys.InheritsFilter("Plan.Ping") + " and override", "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("Plan.Ping") + " and override", "plan.Ping()",   F),

				// Each alternative of the whole name is a path of its own.
				(HierarchyKeys.InheritsFilter("{IRun.Run, IPing.Ping}"),    "both.Run()",    T),
				(HierarchyKeys.InheritsFilter("{IRun.Run, IPing.Ping}"),    "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("{IRun.Run, IPing.Ping}"),    "plan.Ping()",   F),

				// So is each alternative of a type, beside a type that is no name.
				(HierarchyKeys.InheritsFilter("{IRun.Run, int[]}"),         "both.Run()",    T),
				(HierarchyKeys.InheritsFilter("{IPing.Ping, Both?}"),       "pinger.Ping()", T),
				(HierarchyKeys.InheritsFilter("{IPing.Ping, Both?}"),       "job.Run()",     F),
			]);
		}

		[TestMethod]
		public void ANameOfOneSegmentIsATypeOnlyTest()
		{
			Check(
			[
				// A type pattern: `*Service` names no method, so `GetService` of a type that is no service is not taken.
				(HierarchyKeys.InheritsFilter("*Service"),    "locator.GetService()", F),
				(HierarchyKeys.InheritsFilter("Ping"),        "pinger.Ping()",        F),
				(HierarchyKeys.InheritsFilter("**.Ping"),     "pinger.Ping()",        F),

				// Two segments name a method as well.
				(HierarchyKeys.InheritsFilter("*.GetService"), "locator.GetService()", T),
				(HierarchyKeys.InheritsFilter("*.Ping"),       "pinger.Ping()",        T),
			]);
		}

		[TestMethod]
		public void TheMergedKeysAreRefusedWithTheConditionToWriteTest()
		{
			foreach (var filter in new[] { HierarchyKeys.InheritsFilter("Base"), HierarchyKeys.InheritsFilter("IHandler<*>.Handle"), HierarchyKeys.InheritsFilter("Base.Save and public") })
			{
				var reading = FilterV2Reader.Read(filter);

				Assert.AreEqual(0, reading.Diagnostics.Length, $"{filter}: {string.Join("; ", reading.Diagnostics)}");

				var block = FilterBlockBuilder.Build(CascadeLevel.Assembly, [filter]);

				Assert.AreEqual(0, block.Diagnostics.Length, filter);
			}

			foreach (var (filter, hint) in new[]
			{
				(HierarchyKeys.Implements + ": IHandler<*>.Handle", "'inherits: IHandler<*>.Handle'"),
				(HierarchyKeys.Overrides  + ": Base.Save",          "'inherits: Base.Save and override'"),
				(HierarchyKeys.Implements + ": Handle",             "'inherits: *.Handle'"),
				(HierarchyKeys.Implements + ": any",                "'inherits: any'"),
			})
			{
				var reading = FilterV2Reader.Read(filter);

				Assert.AreEqual(FilterV2DiagnosticID.UnknownOrReserved, reading.Diagnostics.Single().Id, filter);
				StringAssert.Contains(reading.Diagnostics.Single().Message, hint, filter);

				var built = FilterBlockBuilder.Build(CascadeLevel.Assembly, [filter]);

				Assert.AreEqual(AspectDiagnosticID.FilterUnknownKeyOrWord, built.Diagnostics.Single().Id, filter);
			}

			// A reference names the one key as well.
			foreach (var word in new[] { HierarchyKeys.Implements, HierarchyKeys.Overrides })
			{
				var reference = FilterV2Reader.Read(HierarchyKeys.Inherits + ": assembly." + word);

				Assert.AreEqual(FilterV2DiagnosticID.InvalidReference, reference.Diagnostics.Single().Id, word);
				StringAssert.Contains(reference.Diagnostics.Single().Message, "'assembly.inherits'", word);
			}

			// The words stay reserved: a name spelt so is written with `@`.
			Assert.AreEqual(0, FilterV2Reader.Read("method: @implements or @overrides").Diagnostics.Length);
		}
	}
}
