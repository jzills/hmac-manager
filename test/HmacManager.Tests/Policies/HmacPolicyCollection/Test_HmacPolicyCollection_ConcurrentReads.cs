using System.Collections.Concurrent;
using HmacManager.Policies;

namespace Unit.Tests.Policies;

[TestFixture]
public class Test_HmacPolicyCollection_ConcurrentReads : TestBase
{
    // Reads used to skip the lock that changes take, so a lookup could miss a policy that was there
    // throughout. Each round starts from an empty collection because it is the resizing that broke them.
    [Test]
    public void Test_ReadsDuringChanges_AlwaysSeeAnUnchangedPolicy()
    {
        var failures = new ConcurrentBag<string>();

        for (var round = 0; round < 1000 && failures.IsEmpty; round++)
        {
            var policies = new HmacPolicyCollection();
            policies.Add(CreatePolicy("Kept"));

            using var stop = new CancellationTokenSource();
            var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        if (policies.Get("Kept") is null || policies.Values.All(policy => policy.Name != "Kept"))
                        {
                            failures.Add("A read missed the policy.");
                            return;
                        }
                    }
                }
                catch (Exception exception)
                {
                    failures.Add(exception.ToString());
                }
            })).ToArray();

            for (var i = 0; i < 100; i++)
            {
                policies.Add(CreatePolicy($"Policy{i}"));
            }

            for (var i = 0; i < 100; i++)
            {
                policies.Remove($"Policy{i}");
            }

            stop.Cancel();
            Task.WaitAll(readers);
        }

        Assert.That(failures, Is.Empty);
    }

    private static HmacPolicy CreatePolicy(string name) =>
        new(name) { Keys = new KeyCredentials { PublicKey = PublicKey, PrivateKey = PrivateKey } };
}
