using System;
using System.Collections.Generic;

namespace FlowKit.Tests
{
    internal static class Check
    {
        private static int _pass;
        private static int _fail;

        public static void Case(string name, Action body)
        {
            try
            {
                body();
                _pass++;
                Console.WriteLine($"  [PASS] {name}");
            }
            catch (Exception e)
            {
                _fail++;
                Console.WriteLine($"  [FAIL] {name}");
                Console.WriteLine($"         {e.GetType().Name}: {e.Message}");
            }
        }

        public static void Eq<T>(T expected, T actual, string what)
        {
            if (!Equals(expected, actual))
                throw new Exception($"{what}：期望 {expected}，实际 {actual}");
        }

        public static void Seq(int[] expected, IList<int> actual, string what)
        {
            if (actual == null) throw new Exception($"{what}：实际为 null");
            if (expected.Length != actual.Count)
                throw new Exception($"{what}：长度不一致，期望 {expected.Length}，实际 {actual.Count}");
            for (int i = 0; i < expected.Length; i++)
                if (expected[i] != actual[i])
                    throw new Exception($"{what}：第 {i} 项期望 {expected[i]}，实际 {actual[i]}");
        }

        public static void True(bool cond, string what)
        {
            if (!cond) throw new Exception(what);
        }

        public static void Throws<TEx>(Action body, string what) where TEx : Exception
        {
            ThrowsAndReturns<TEx>(body, what);
        }

        /// <summary>同 Throws，但把异常实例带回来，方便进一步检查文案。</summary>
        public static TEx ThrowsAndReturns<TEx>(Action body, string what) where TEx : Exception
        {
            try
            {
                body();
            }
            catch (TEx e)
            {
                return e;
            }
            catch (Exception e)
            {
                throw new Exception($"{what}：期望 {typeof(TEx).Name}，实际抛了 {e.GetType().Name}（{e.Message}）");
            }
            throw new Exception($"{what}：期望 {typeof(TEx).Name}，但没有抛异常");
        }

        public static int Summary()
        {
            Console.WriteLine();
            Console.WriteLine($"  通过 {_pass}，失败 {_fail}");
            return _fail == 0 ? 0 : 1;
        }
    }
}
