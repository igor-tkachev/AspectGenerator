using System;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests.FilterV2Oracle
{
	/// <summary>
	/// The records of the frozen 1.1 baselines that write <c>**</c> as a whole type pattern (<c>returns: **</c>). It reads as
	/// any type, so version 2 decides every target of the fixture as 1.1 did, once the project-only default of an assembly
	/// filter is out of the count. <c>**?</c> differs by the predicted row of <c>?</c>, which 1.1 read as one character.
	/// The counts are also pinned in <c>differential-summary.txt</c>.
	/// </summary>
	[TestClass]
	public class V1V2DifferentialAnyTypeTests
	{
		[TestMethod]
		public void RecordsWithAWholeTypeDoubleStarDecideAs11DidTest()
		{
			var differential = new V1V2Differential();
			var records      = new[] { "curated", "escapes", "mutations" }
				.SelectMany(static f => FrozenBaseline.Read(f).Records)
				.Select(differential.Classify)
				.Where(V1V2Differential.WritesWholeTypeDoubleStar)
				.ToList();

			Assert.AreEqual(3, records.Count);

			foreach (var record in records)
			{
				var label = $"{record.Record.File}:{record.Record.Line} '{record.Record.Input}'";

				Assert.IsTrue(record.Class == V1V2Differential.Same || record.Class.StartsWith("predicted", StringComparison.Ordinal), $"{label}: {record.Class}");

				if (!record.Record.Input.Contains("**?", StringComparison.Ordinal))
					Assert.AreEqual(0, differential.TargetsApart(record, beyondProject: true).Count, $"{label}: it decides as 1.1 did where it reaches the same methods.");
			}
		}
	}
}
