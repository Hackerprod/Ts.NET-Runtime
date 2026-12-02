using TypeSharp.VM.Interpreter;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 3: the option object is ON by default and is captured (not shared) when a runtime is built.
public sealed class NullishReadOptionTests
{
    [Fact]
    public void DefaultsAreOn()
    {
        Assert.True(new VMRuntimeOptions().ThrowOnNullishMemberRead);
        Assert.True(new Interpreter().ThrowOnNullishMemberRead);
        Assert.True(new Interpreter(new VMRuntimeLimits(), null).ThrowOnNullishMemberRead);
    }

    [Fact]
    public void InterpreterSnapshotsTheOptionsObject()
    {
        var options = new VMRuntimeOptions { ThrowOnNullishMemberRead = false };
        var interpreter = new Interpreter(new VMRuntimeLimits(), options);
        options.ThrowOnNullishMemberRead = true;
        Assert.False(interpreter.ThrowOnNullishMemberRead);
        var other = new Interpreter(new VMRuntimeLimits(), options);
        Assert.True(other.ThrowOnNullishMemberRead);
    }
}
