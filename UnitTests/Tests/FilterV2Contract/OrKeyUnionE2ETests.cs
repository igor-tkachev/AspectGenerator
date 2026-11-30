using System;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests
{
	/// <summary>A bare name after <c>or</c> that takes the key on its left, through the generator.</summary>
	public partial class CompilerTests
	{
		const string OrKeySource =
			"""
			namespace AspectGenerator.Tests.GeneratorDriver
			{
				class OrderService { public void Save() { } }
				class NightJob     { public void Run() { } }

				/*WORKER*/
				class Worker
				{
					public void Job() { }
					public void Rest() { }
				}

				static class Calls
				{
					public static int Count() { return 1; }

					public static string Name() { return ""; }

					public static void Run(OrderService service, NightJob job, Worker worker)
					{
						service.Save();
						job.Run();
						worker.Job();
						worker.Rest();
						Count();
						Name();
						int.Parse("1");
					}
				}
			}
			""";

		static readonly string[] OrKeyCalls = ["service.Save()", "job.Run()", "worker.Job()", "worker.Rest()", "Count()", "Name()", "int.Parse(\"1\")"];

		static string OrKeySelected(string filter, string? workerFilter = null)
		{
			var source = "[assembly: AspectGenerator.Tests.GeneratorDriver.Log(TargetFilter = \"" + filter + "\")]\n"
				+ OrKeySource.Replace("/*WORKER*/", workerFilter is null ? "" : "[Log(TargetFilter = \"" + workerFilter + "\")]", StringComparison.Ordinal);
			var result = RunSelection(source);

			Assert.AreEqual("", DescribeDiagnostics(result), filter + ": " + DescribeDiagnostics(result));

			return string.Join(", ", OrKeyCalls.Where(c => CountIntercepted(result, c) > 0));
		}

		[TestMethod]
		public void BareNameAfterOrTakesTheKeyOnItsLeftTest()
		{
			// Two types: the methods of either, and not a method named Job.
			Assert.AreEqual("service.Save(), job.Run()", OrKeySelected("type: *Service or *Job"));
			Assert.AreEqual("service.Save(), job.Run()", OrKeySelected("type: *Service or type: *Job"));
			Assert.AreEqual("service.Save(), worker.Job()", OrKeySelected("type: *Service or method: Job"));

			// Two return types, inside the project: neither names a place, so the BCL's int.Parse stays out; a method name
			// would have named one.
			Assert.AreEqual("Count(), Name()", OrKeySelected("returns: int or string"));
			Assert.AreEqual("Count(), int.Parse(\"1\")", OrKeySelected("returns: int or method: string"));
		}

		/// <summary>
		/// An assembly line of two types declares the location only. A type filter below it decides its own methods either
		/// way; what changes is that the line no longer selects methods named <c>*Job</c> in other types. Under an aspect
		/// default that declares the method, the line leaves that method in force, where a method name in it replaced it.
		/// </summary>
		[TestMethod]
		public void ALineOfTwoTypesDeclaresTheLocationOnlyInTheCascadeTest()
		{
			Assert.AreEqual("service.Save(), job.Run(), worker.Job()", OrKeySelected("type: *Service or *Job",        "method: Job"));
			Assert.AreEqual("service.Save(), worker.Job()",            OrKeySelected("type: *Service or method: *Job", "method: Job"));
			Assert.AreEqual("service.Save(), job.Run(), worker.Rest()", OrKeySelected("type: *Service or *Job",        "method: Rest"));
			Assert.AreEqual("service.Save(), worker.Rest()",            OrKeySelected("type: *Service or method: *Job", "method: Rest"));

			Assert.AreEqual("service.Save()",               UnderDefault("method: Save*", "type: *Service or *Job"));
			Assert.AreEqual("service.Save(), worker.Job()", UnderDefault("method: Save*", "type: *Service or method: *Job"));
		}

		static string UnderDefault(string defaultFilter, string filter)
		{
			var result = RunGenerator(
			[
				ExplainAspect(defaultFilter),
				"[assembly: AspectGenerator.Tests.GeneratorDriver.Log(TargetFilter = \"" + filter + "\")]\n" + OrKeySource.Replace("/*WORKER*/", "", StringComparison.Ordinal),
			]);

			Assert.AreEqual("", DescribeDiagnostics(result), filter + ": " + DescribeDiagnostics(result));

			return string.Join(", ", OrKeyCalls.Where(c => CountIntercepted(result, c) > 0));
		}

		[TestMethod]
		public void ALentKeyIsShownWithTheKeyTest()
		{
			var report = ExplainReport(
				[
					ExplainAspect(),
					"[assembly: AspectGenerator.Tests.GeneratorDriver.Log(TargetFilter = \"type: *Service or *Job\")]\n" + OrKeySource.Replace("/*WORKER*/", "", StringComparison.Ordinal),
				],
				trace: true);

			var tables = ExplainTables(ReportSection(report, "Explained Methods"));
			var job    = tables.Single(static t => t.Method.EndsWith("NightJob.Run()", StringComparison.Ordinal)).Text;
			var worker = tables.Single(static t => t.Method.EndsWith("Worker.Job()", StringComparison.Ordinal)).Text;

			StringAssert.Contains(job,    "type: *Job");
			StringAssert.Contains(worker, "type: *Job");
			StringAssert.Contains(worker, "selected: no");
			AssertExplanationsAgreeWithTheSelection(report, "Explained Methods");
		}
	}
}
