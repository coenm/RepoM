namespace EasyTestFileXunit;

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using global::EasyTestFile;
using global::EasyTestFile.Internals;
using Xunit;
using Xunit.v3;

public static class EasyTestFile
{
    public static TestFile Load(
        EasyTestFileSettings? settings = null,
        [CallerFilePath] string sourceFile = "",
        [CallerMemberName] string method = "")
    {
        if (TestContext.Current.TestClass is not IXunitTestClass testClass
            || TestContext.Current.TestMethod is not IXunitTestMethod testMethod)
        {
            throw new InvalidOperationException("EasyTestFile requires an executing xUnit test.");
        }

        return new TestFile(
            settings,
            new TestAssemblyInfo(testClass.Class.Assembly),
            new TestMethodInfo(testMethod.Method, sourceFile, method));
    }

    public static Task<string> LoadAsText(
        EasyTestFileSettings? settings = null,
        [CallerFilePath] string sourceFile = "",
        [CallerMemberName] string method = "")
        => Load(settings, sourceFile, method).AsText();

    public static Task<Stream> LoadAsStream(
        EasyTestFileSettings? settings = null,
        [CallerFilePath] string sourceFile = "",
        [CallerMemberName] string method = "")
        => Load(settings, sourceFile, method).AsStream();
}
