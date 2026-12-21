using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OracleTracer.Tests.Support;

internal sealed class TestRunner
{
    private readonly List<TestCase> _cases = new();
    private int _passed;
    private int _failed;

    public void Add(string name, Action test) =>
        _cases.Add(new TestCase(name, test));

    public void AddAsync(string name, Func<Task> test) =>
        _cases.Add(new TestCase(name, () => test().GetAwaiter().GetResult()));

    public int RunAll()
    {
        foreach (TestCase testCase in _cases)
        {
            Run(testCase.Name, testCase.Test);
        }

        Console.WriteLine();
        Console.WriteLine(_passed.ToString() + " passed, " + _failed.ToString() + " failed.");
        return _failed == 0 ? 0 : 1;
    }

    private void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private sealed class TestCase
    {
        public TestCase(string name, Action test)
        {
            Name = name;
            Test = test;
        }

        public string Name { get; }
        public Action Test { get; }
    }
}
