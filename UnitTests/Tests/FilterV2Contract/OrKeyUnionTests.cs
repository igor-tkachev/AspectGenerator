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

			// A name that does not head its operand is a method name, as after any `and`.
			Reads("type: A or public and B",              "or{Type: A, and{[Public], [sig B]}}");
			Reads("public and Save* or Get* and static",  "or{and{[Public], [sig Save*]}, and{[sig Get*], [Static]}}");
			Reads("method: A or B and public",            "or{Method: A, and{[sig B], [Public]}}");

			// A name heading an operand after one that holds a key: refused whatever the left operand is.
			// The parentheses go around the key condition the name leans on and the name, and the suggestion reads.
			foreach (var (text, parentheses, key) in new[]
			{
				("public and type: A or B and static",  "'public and (type: A or B) and static'",  "'public and type: A or (type: B and static)'"),
				("(type: A) or B and public",           "'(type: A or B) and public'",             "'(type: A) or (type: B and public)'"),
				("not type: A or B and public",         null,                                      "'not type: A or (type: B and public)'"),
				("type: A and type: C or B and public", "'type: A and (type: C or B) and public'", "'type: A and type: C or (type: B and public)'"),
			})
			{
				var message = Refuses(text, FilterV2DiagnosticID.SyntaxError, "B").Message;

				StringAssert.Contains(message, key, text);

				if (parentheses is null)
				{
					Assert.IsFalse(message.Contains("parentheses", StringComparison.Ordinal), message);
					continue;
				}

				StringAssert.Contains(message, parentheses, text);
				Assert.AreEqual(0, FilterV2Reader.Read(parentheses.Trim('\'')).Diagnostics.Length, parentheses);
			}

			// One error per operand: on the name that heads it, with a rewrite that reads.
			var chain = Refuses("type: A or B and C and D", FilterV2DiagnosticID.SyntaxError, "B");

			StringAssert.Contains(chain.Message, "'(type: A or B) and C and D'");
			Reads("(type: A or B) and C and D", "and{(or{Type: A, Type: B}), [sig C], [sig D]}");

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

		/// <summary>A namespace has no type arguments: a method name after <c>namespace: … or</c> is refused, not read as a namespace that never holds.</summary>
		[TestMethod]
		public void NamespaceTakesNoTypeArgumentsTest()
		{
			StringAssert.Contains(Refuses("namespace: Acme.** or List<int>.Add", FilterV2DiagnosticID.InvalidPattern, "<int>").Message, "for a method write 'method: List<int>.Add'");
			Assert.IsFalse(Refuses("namespace: Box<int>", FilterV2DiagnosticID.InvalidPattern, "<int>").Message.Contains("method:", StringComparison.Ordinal));
			Refuses("namespace: {A,B<*>}.C",     FilterV2DiagnosticID.InvalidPattern, "<*>");
			Reads("namespace: Acme.** or Save*", "or{Namespace: Acme.**, Namespace: Save*}");
		}

		/// <summary>A value after <c>or</c> that the key reads but that is no bare name: the grammar's error says how to write it.</summary>
		[TestMethod]
		public void ValueThatIsNoBareNameTest()
		{
			StringAssert.Contains(FilterV2Reader.Read("returns: int or int[]").Diagnostics.Single().Message,           "write the key, 'returns: int[]'");
			StringAssert.Contains(FilterV2Reader.Read("returns: int or (int, string)").Diagnostics.Single().Message,   "write the key, 'returns: (int, string)'");
			StringAssert.Contains(FilterV2Reader.Read("param: int or ref int").Diagnostics.Single().Message,           "write the key, 'param: ref int'");
			StringAssert.Contains(FilterV2Reader.Read("type: A or B or int[]").Diagnostics.Single().Message,           "write the key, 'type: int[]'");

			// No hint where the key cannot read the value either, or where no key lends.
			Assert.IsFalse(FilterV2Reader.Read("type: A or B<").Diagnostics.Single().Message.Contains("write the key", StringComparison.Ordinal));
			Assert.IsFalse(FilterV2Reader.Read("method: A or int[]").Diagnostics.Single().Message.Contains("write the key", StringComparison.Ordinal));
			Assert.IsFalse(FilterV2Reader.Read("public or int[]").Diagnostics.Single().Message.Contains("write the key", StringComparison.Ordinal));
		}

		/// <summary>A message quotes a bounded part of the filter: many errors in one long chain stay linear in its length.</summary>
		[TestMethod]
		public void MessagesStayShortTest()
		{
			var text    = "type: A" + string.Concat(Enumerable.Repeat(" or B and public or type: C", 2000));
			var reading = FilterV2Reader.Read(text);

			Assert.AreEqual(2000, reading.Diagnostics.Length);
			Assert.IsTrue(reading.Diagnostics.All(static d => d.Message.Length < 600), reading.Diagnostics.Max(static d => d.Message.Length).ToString());
		}

		/// <summary>
		/// A lent value is the value the key reads: for every lending key, the tree of <c>k: Q or V</c> at <c>V</c> is the tree
		/// of <c>k: V</c> moved to where <c>V</c> stands, span by span.
		/// </summary>
		[TestMethod]
		public void LentValueIsTheKeyedValueMovedTest()
		{
			string[] keys   = ["namespace", "type", "attribute", "inherits", "implements", "returns", "param"];
			string[] values = ["A", "*", "**.A", "global::A.B", "@static", "\"<Main>$\"", "{A,B}C", "A.{B,C}", "List<int>", "Dictionary<*,List<int?>>", "A<(int, string)>", "A<{int[],string}>", "A<delegate*<int, void>>", "int"];
			var    checkedPairs = 0;

			foreach (var key in keys)
			{
				foreach (var value in values)
				{
					var direct = FilterV2Reader.Read(key + ": " + value);
					var prefix = key + ": Q or ";
					var lent   = FilterV2Reader.Read(prefix + value);

					if (direct.HasErrors || lent.HasErrors)
					{
						Assert.AreEqual(direct.HasErrors, lent.HasErrors, $"{key}: {value}");
						continue;
					}

					var expected = Spans(((KeyConditionSyntax)direct.Item!.Lines.Single().Expression).Value, prefix.Length - key.Length - 2);
					var actual   = Spans(((KeyConditionSyntax)((OrExpressionSyntax)lent.Item!.Lines.Single().Expression).Operands[1]).Value, 0);

					Assert.AreEqual(expected, actual, $"{key}: {value}");
					checkedPairs++;
				}
			}

			Assert.IsTrue(checkedPairs > 80, checkedPairs.ToString());
		}

		/// <summary>Every node below a value: its type and its span, moved by <paramref name="offset"/>.</summary>
		static string Spans(FilterSyntaxNode root, int offset)
		{
			var builder = new System.Text.StringBuilder();
			var stack   = new System.Collections.Generic.Stack<FilterSyntaxNode>();

			stack.Push(root);

			while (stack.Count > 0)
			{
				var node = stack.Pop();

				builder.Append(node.GetType().Name).Append('@').Append(node.Span.Start + offset).Append('+').Append(node.Span.Length).Append(' ');

				foreach (var child in node.Children.Reverse())
					stack.Push(child);
			}

			return builder.ToString();
		}

		[TestMethod]
		public void AnyStandsAloneTest()
		{
			// `any` lends its key like any value, and the line is a compound line with `any` in it, which the block refuses.
			Reads("type: any or B", "or{Type: any, Type: B}");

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
