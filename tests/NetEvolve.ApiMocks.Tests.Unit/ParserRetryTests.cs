namespace NetEvolve.ApiMocks.Tests.Unit;

using System.Text.RegularExpressions;

public class ParserRetryTests
{
    [Test]
    [Arguments(0)]
    [Arguments(4)]
    public async Task A_timeout_of_the_parser_parses_again(int timeouts)
    {
        var calls = 0;

        var result = OpenApiLoader.RetryOnRegexTimeout(() =>
            ++calls > timeouts ? calls : throw new RegexMatchTimeoutException()
        );

        _ = await Assert.That(result).IsEqualTo(timeouts + 1);
    }

    [Test]
    public async Task A_lasting_timeout_is_not_retried_forever()
    {
        var calls = 0;

        _ = await Assert
            .That(() =>
                OpenApiLoader.RetryOnRegexTimeout<int>(() => ++calls > 0 ? throw new RegexMatchTimeoutException() : 0)
            )
            .Throws<RegexMatchTimeoutException>();
        _ = await Assert.That(calls).IsEqualTo(5);
    }
}
