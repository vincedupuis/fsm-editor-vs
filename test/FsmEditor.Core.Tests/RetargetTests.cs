using System.IO;
using FsmEditor.Core;
using Xunit;

namespace FsmEditor.Core.Tests
{
    /// <summary>
    /// The submachine paths that follow a machine renamed after its name, as test/unit/retarget.test.ts of the VS Code
    /// edition checks them.
    /// </summary>
    public class RetargetTests
    {
        private static readonly string W = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "w"));
        private static string At(params string[] parts) => Path.Combine(W, Path.Combine(parts));

        [Fact]
        public void PointsThePathsThatLeadToTheRenamedFileToItsNewName()
        {
            var order = TestFiles.Example("Order.fsm");
            Assert.Equal(order.Replace("\"submachine\": \"Payment.fsm\"", "\"submachine\": \"Checkout.fsm\""), Hrefs.Retarget(order, At("Order.fsm"), At("Payment.fsm"), At("Checkout.fsm")));
        }

        [Fact]
        public void ResolvesThePathsFromTheReferencingFilesFolder()
        {
            var text = "{\"states\": [{\"submachine\": \"../lib/./Payment.fsm\"}, {\"submachine\": \"Payment.fsm\"}]}";
            Assert.Equal(
                "{\"states\": [{\"submachine\": \"../lib/Pay.fsm\"}, {\"submachine\": \"Payment.fsm\"}]}",
                Hrefs.Retarget(text, At("app", "Order.fsm"), At("lib", "Payment.fsm"), At("lib", "Pay.fsm")));
        }

        [Fact]
        public void LeavesAFileThatUsesAnotherMachineAsItIs()
        {
            var order = TestFiles.Example("Order.fsm");
            Assert.Equal(order, Hrefs.Retarget(order, At("Order.fsm"), At("Other.fsm"), At("Checkout.fsm")));
            Assert.Equal(order, Hrefs.Retarget(order, At("elsewhere", "Order.fsm"), At("Payment.fsm"), At("Checkout.fsm")));
        }

        [Fact]
        public void ReadsEscapesInThePathAndChangesNoDocumentationThatQuotesOne()
        {
            var text = "{\"documentation\": \"\\\"submachine\\\": \\\"Payment.fsm\\\"\", \"submachine\": \"Pay\\u006dent.fsm\"}";
            Assert.Equal(
                "{\"documentation\": \"\\\"submachine\\\": \\\"Payment.fsm\\\"\", \"submachine\": \"Checkout.fsm\"}",
                Hrefs.Retarget(text, At("Order.fsm"), At("Payment.fsm"), At("Checkout.fsm")));
        }
    }
}
