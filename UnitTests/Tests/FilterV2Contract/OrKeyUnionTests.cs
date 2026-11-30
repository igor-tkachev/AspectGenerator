using System;
using System.Linq;

using AspectGenerator.Cascade;
using AspectGenerator.FilterV2;
using AspectGenerator.TargetFilterBinding;
using AspectGenerator.Tests.FilterV2;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests.FilterV2Contract
{
	/// <summary>
	/// A bare name after <c>or</c> takes the key of the condition on its left as a whole operand, and only there:
	/// <c>type: *Service or *Job</c> is two types. Where the key could be meant only across the precedence of <c>and</c>
	/// over <c>or</c>, or across parentheses, the name is a syntax error that says where the parentheses or the key go.
	/// </summary>
	[TestClass]
	public class OrKeyUnionTests
	{
		static void Reads(string text, string expected)
		{
			var reading = FilterV2Reader.Read(text);

			Assert.AreEqual(0, reading.Diagnostics.Length, $"'{text}': {string.Join("; ", reading.Diagnostics)}");
			Assert.AreEqual(expected, FilterV2Print.Item(reading.Item!), text);
		}

		static FilterDiagnostic Refuses(string text, string id, string at)
		{
			var reading = FilterV2Reader.Read(text);

			Assert.AreEqual(1, reading.Diagnostics.Length, $"'{text}': {string.Join("; ", reading.Diagnostics)}");

			var diagnostic = reading.Diagnostics[0];

			Assert.AreEqual(id, diagnostic.Id, $"'{text}': {diagnostic}");
			Assert.AreEqual(at, text.Substring(diagnostic.Span.Start, diagnostic.Span.Length), $"'{text}': {diagnostic}");

			return diagnostic;
		}

		[TestMethod]
		public void LentKeyTest()
		{
			Reads("type: *Service or *Job",           "or{Type: *Service, Type: *Job}");
			Reads("type: A or B or C",                "or{Type: A, Type: B, Type: C}");
			Reads("returns: int or string",           "or{Returns: int, Returns: string}");
			Reads("namespace: A.** or B.**",          "or{Namespace: A.**, Namespace: B.**}");
			Reads("attribute: A or B",                "or{Attribute: A, Attribute: B}");
			Reads("param: int or string",             "or{Param: int, Param: string}");
			Reads("inherits: IFoo or IBar",           "or{Inherits: IFoo, Inherits: IBar}");
			Reads("implements: IFoo.Run or IBar.Run", "or{Implements: IFoo.Run, Implements: IBar.Run}");
			Reads("type: assembly.location or B",     "or{Type: assembly->location, Type: B}");
			Reads("- type: A or B",                   "- or{Type: A, Type: B}");
			Reads("(type: A or B) and public",        "and{(or{Type: A, Type: B}), [Public]}");
			Reads("type: A\n  or B",                  "or{Type: A, Type: B}");
			Reads("type: A or B<int> or {C,D}Job",    "or{Type: A, Type: B<int>, Type: {C,D}Job}");

			// A key never crosses an item or a line.
			Reads("type: A\nB",                       "Type: A | [sig B]");
		}

		[TestMethod]
		public void MethodNameTest()
		{
			Reads("type: A or method: B or C",  "or{Type: A, Method: B, [sig C]}");
			Reads("method: B or C or type: D",  "or{Method: B, [sig C], Type: D}");
			Reads("method: Save* or Get*",      "or{Method: Save*, [sig Get*]}");
			Reads("Save* or type: X",           "or{[sig Save*], Type: X}");
			Reads("public and Save* or Get*",   "or{and{[Public], [sig Save*]}, [sig Get*]}");
			Reads("returns: Task and *Async",   "and{Returns: Task, [sig *Async]}");
			Reads("Save* or Get*",              "or{[sig Save*], [sig Get*]}");

			// Not bare: words, a parameter list or a return type make a compact signature of several conditions.
			Reads("type: A or public",          "or{Type: A, [Public]}");
			Reads("type: A or Save(int)",       "or{Type: A, [sig Save(int)]}");
			Reads("type: A or Save: Task",      "or{Type: A, [sig Save : Task]}");
			Reads("type: A or public Save*",    "or{Type: A, [Public sig Save*]}");
		}

		[TestMethod]
		public void SpansTest()
		{
			var text    = "returns: int or global::System.String";
			var reading = FilterV2Reader.Read(text);
			var or      = (OrExpressionSyntax)reading.Item!.Lines.Single().Expression;
			var lent    = (KeyConditionSyntax)or.Operands[1];

			Assert.IsTrue(lent.IsLent);
			Assert.IsFalse(((KeyConditionSyntax)or.Operands[0]).IsLent);
			Assert.AreEqual("global::System.String", text.Substring(lent.Span.Start, lent.Span.Length));
			Assert.AreEqual("returns", text.Substring(lent.KeySpan.Start, lent.KeySpan.Length));

			var returns = (ReturnsPatternSyntax)lent.Value;
			var name    = ((NamedTypeSyntax)returns.Type.Core).Name;

			Assert.AreEqual("global::System.String", text.Substring(returns.Span.Start, returns.Span.Length));
			Assert.AreEqual("global::", text.Substring(name.Global!.Value.Start, name.Global.Value.Length));
			Assert.AreEqual("String", text.Substring(name.Segments[1].Span.Start, name.Segments[1].Span.Length));

			// Read as after the key: an escaped keyword, quoted text, a C# alias.
			Reads("type: *.@static or X.@static",  "or{Type: *.static, Type: X.static}");
			Reads("type: A or \"<Main>$\"",         "or{Type: A, Type: \"<Main>$\"}");
			Reads("param: string or int",          "or{Param: string, Param: int}");

			// An error inside the name stands where the name does.
			Refuses("type: A or B<>",      FilterV2DiagnosticID.SyntaxError, "<>");
			Refuses("type: A or B.static", FilterV2DiagnosticID.SyntaxError, "static");
			Refuses("type: A or Save**",   FilterV2DiagnosticID.InvalidPattern, "**");

			// A bare name is a name: '?' after it is no nullable type, whatever key it would take.
			StringAssert.Contains(Refuses("param: int or int?", FilterV2DiagnosticID.InvalidPattern, "?").Message, "write the key, 'param: int?'");

			var open = FilterV2Reader.Read("type: A or B<");

			Assert.IsTrue(open.Diagnostics.Single().Span.Start >= "type: A or ".Length, open.Diagnostics.Single().ToString());
		}

		[TestMethod]
		public void PrecedenceTest()
		{
			// Inside the operand after a key that would lend.
			var and = Refuses("type: A or B and public", FilterV2DiagnosticID.SyntaxError, "B");

			Assert.AreEqual(
				"After 'or', a bare name takes the key on its left only as a whole operand: put the parentheses where you mean them, " +
				"'(type: A or B) and public', or write the key, 'type: A or (type: B and public)'; for a method write 'method: B'.",
				and.Message);

			StringAssert.Contains(Refuses("type: A or not B",    FilterV2DiagnosticID.SyntaxError, "B").Message, "'type: A or not type: B'");
			StringAssert.Contains(Refuses("type: A or (B or C)", FilterV2DiagnosticID.SyntaxError, "B").Message, "'type: A or (type: B or C)'");
			StringAssert.Contains(Refuses("type: A or B or (C)", FilterV2DiagnosticID.SyntaxError, "C").Message, "drop the parentheses, 'type: A or B or C'");
			StringAssert.Contains(Refuses("type: A or public and B", FilterV2DiagnosticID.SyntaxError, "B").Message, "'type: A or public and type: B'");

			// After an operand that is no single condition but holds a key condition.
			StringAssert.Contains(Refuses("public and type: A or B",     FilterV2DiagnosticID.SyntaxError, "B").Message, "'public and (type: A or B)'");
			StringAssert.Contains(Refuses("not type: A or B",            FilterV2DiagnosticID.SyntaxError, "B").Message, "'not type: A or type: B'");
			StringAssert.Contains(Refuses("type: A and type: C or B",    FilterV2DiagnosticID.SyntaxError, "B").Message, "'type: A and (type: C or B)'");
			StringAssert.Contains(Refuses("(type: A) or B",              FilterV2DiagnosticID.SyntaxError, "B").Message, "drop the parentheses, 'type: A or B'");
			StringAssert.Contains(Refuses("(type: A or B) or C",         FilterV2DiagnosticID.SyntaxError, "C").Message, "drop the parentheses, 'type: A or B or C'");
			StringAssert.Contains(Refuses("namespace: N or (type: A) or B", FilterV2DiagnosticID.SyntaxError, "B").Message, "drop the parentheses, 'namespace: N or type: A or B'");

			// A key whose value cannot be a name.
			StringAssert.Contains(Refuses("params: (int) or B", FilterV2DiagnosticID.SyntaxError, "B").Message, "'B' cannot be a value of 'params:'");
			StringAssert.Contains(Refuses("static: any or B",   FilterV2DiagnosticID.SyntaxError, "B").Message, "'B' cannot be a value of 'static:'");
		}

		[TestMethod]
		public void AnyStandsAloneTest()
		{
			// `any` lends nothing: the line is what it was, a compound line with `any` in it, which the block refuses.
			Reads("type: any or B", "or{Type: any, [sig B]}");

			var block = FilterBlockBuilder.Build(CascadeLevel.Type, ["type: any or B"]);

			Assert.AreEqual(FilterV2DiagnosticID.InvalidAny, block.Diagnostics.Single().Id, string.Join("; ", block.Diagnostics));
		}

		/// <summary>A lent condition is shown with its key, and two includes of one key are joined in the short form.</summary>
		[TestMethod]
		public void WrittenWithKeyTest()
		{
			var lent = FilterBlockBuilder.Build(CascadeLevel.Type, ["type: A or B\ntype: C"]).Diagnostics.Single();

			Assert.AreEqual(CascadeDiagnosticIds.RepeatedInclude, lent.Id);
			StringAssert.Contains(lent.Message, "is included by 'type: A or type: B' and again by 'type: C'");
			StringAssert.Contains(lent.Message, "Write them as one line: 'type: A or type: B or type: C' (either)");

			var keyed = FilterBlockBuilder.Build(CascadeLevel.Type, ["type: A\ntype: B"]).Diagnostics.Single();

			StringAssert.Contains(keyed.Message, "Write them as one line: 'type: A or B' (either) or 'type: A and type: B' (both).");

			var method = FilterBlockBuilder.Build(CascadeLevel.Type, ["method: Save\nmethod: Load"]).Diagnostics.Single();

			StringAssert.Contains(method.Message, "Write them as one line: 'method: Save or Load' (either) or 'method: Save and method: Load' (both).");

			// A value that is no bare name keeps its key.
			var array = FilterBlockBuilder.Build(CascadeLevel.Type, ["returns: int\nreturns: int[]"]).Diagnostics.Single();

			StringAssert.Contains(array.Message, "Write them as one line: 'returns: int or returns: int[]' (either)");

			// The lines of a block are read with their lent conditions: one include of the location.
			var block = FilterBlockBuilder.Build(CascadeLevel.Type, ["type: *Service or *Job"]);

			Assert.AreEqual(0, block.Diagnostics.Length, string.Join("; ", block.Diagnostics));
			Assert.AreEqual(CascadeProperty.Location, block.Block.Declarations.Single(static d => !d.IsImplicit).Properties);
		}
	}
}
