using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages.Admin;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class RiskRulesPageTests
{
    private const string MaxSingleId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7a01";
    private const string DailyId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7a02";
    private const string VelocityId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7a03";
    private const string RulesPath = "/api/risk/rules";

    private static StubGateway Gateway() => new StubGateway().OnGet(RulesPath, Json(HttpStatusCode.OK, Rules()));

    private static string Rules() => """{"items":[""" + string.Join(",",
        RuleJson(MaxSingleId, "MaxSingleAmount", "TRY", thresholdMinor: 5_000_000),
        RuleJson(DailyId, "DailyAmountLimit", "TRY", thresholdMinor: 20_000_000, enabled: false),
        RuleJson(VelocityId, "VelocityLimit", maxCount: 10, windowSeconds: 60)) + "]}";

    [Fact]
    public void Rules_are_listed_with_the_parameters_that_apply_to_each()
    {
        using var context = CreateContext(Gateway(), "/admin/risk-rules");

        var page = context.Render<RiskRules>();

        page.WaitForAssertion(() => page.FindAll("tr[data-testid='rule-row']").Count.ShouldBe(3));
        var rows = page.FindAll("tr[data-testid='rule-row']");
        rows.Select(row => row.GetAttribute("data-rule-id")).ShouldBe([MaxSingleId, DailyId, VelocityId]);
        rows[0].QuerySelector("[data-testid='rule-code']")!.TextContent.ShouldBe("MaxSingleAmount");
        rows[0].QuerySelector("[data-testid='rule-parameters']")!.TextContent.ShouldBe("Threshold 50000.00 TRY");
        rows[1].QuerySelector("[data-testid='rule-enabled']")!.TextContent.ShouldBe("No");
        rows[2].QuerySelector("[data-testid='rule-parameters']")!.TextContent.ShouldBe("At most 10 in 60 s");
        rows[2].QuerySelector("[data-testid='rule-enabled']")!.TextContent.ShouldBe("Yes");
    }

    [Fact]
    public void Risk_rule_edit_sends_only_applicable_fields()
    {
        var gateway = Gateway()
            .On(HttpMethod.Put, RulesPath + "/" + MaxSingleId, Json(HttpStatusCode.OK, RuleJson(MaxSingleId, "MaxSingleAmount", "TRY", thresholdMinor: 123_450, enabled: false)))
            .On(HttpMethod.Put, RulesPath + "/" + VelocityId, Json(HttpStatusCode.OK, RuleJson(VelocityId, "VelocityLimit", maxCount: 5, windowSeconds: 30)));
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='rule-row']").Count.ShouldBe(3));

        // An amount rule: only the threshold (through the amount input, in minor units) and the flag. No count, no window.
        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();
        page.FindAll("input[name='max-count']").ShouldBeEmpty();
        page.FindAll("input[name='window-seconds']").ShouldBeEmpty();
        page.Find("input[name='threshold']").GetAttribute("value").ShouldBe("50000.00");
        page.Find("input[name='threshold']").Change("1234.50");
        page.Find("input[name='enabled']").Change(false);
        page.Find("button[data-testid='rule-save']").Click();
        page.WaitForAssertion(() => gateway.To(HttpMethod.Put, RulesPath + "/" + MaxSingleId).Count.ShouldBe(1));
        page.WaitForAssertion(() => page.FindAll("form[data-testid='rule-form']").ShouldBeEmpty());

        // A velocity rule: only the count, the window and the flag. No threshold.
        page.Find($"tr[data-rule-id='{VelocityId}'] button[data-testid='rule-edit']").Click();
        page.FindAll("input[name='threshold']").ShouldBeEmpty();
        page.Find("input[name='max-count']").GetAttribute("value").ShouldBe("10");
        page.Find("input[name='window-seconds']").GetAttribute("value").ShouldBe("60");
        page.Find("input[name='max-count']").Change("5");
        page.Find("input[name='window-seconds']").Change("30");
        page.Find("button[data-testid='rule-save']").Click();
        page.WaitForAssertion(() => gateway.To(HttpMethod.Put, RulesPath + "/" + VelocityId).Count.ShouldBe(1));

        var amountBody = gateway.To(HttpMethod.Put, RulesPath + "/" + MaxSingleId).Single();
        amountBody.Body.ShouldBe("""{"thresholdMinor":123450,"enabled":false}""");
        amountBody.IdempotencyKey.ShouldBeNull();
        amountBody.Authorization.ShouldBe("Bearer access-of-sid-1");
        gateway.To(HttpMethod.Put, RulesPath + "/" + VelocityId).Single().Body.ShouldBe("""{"maxCount":5,"windowSeconds":30,"enabled":true}""");
    }

    [Fact]
    public void A_saved_rule_replaces_its_row_with_what_the_api_answered_and_closes_the_form()
    {
        var gateway = Gateway().On(HttpMethod.Put, RulesPath + "/" + DailyId,
            Json(HttpStatusCode.OK, RuleJson(DailyId, "DailyAmountLimit", "TRY", thresholdMinor: 30_000_000, enabled: true)));
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='rule-row']").Count.ShouldBe(3));
        page.Find($"tr[data-rule-id='{DailyId}'] button[data-testid='rule-edit']").Click();

        page.Find("input[name='threshold']").Change("300000");
        page.Find("input[name='enabled']").Change(true);
        page.Find("button[data-testid='rule-save']").Click();

        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{DailyId}'] [data-testid='rule-parameters']").TextContent.ShouldBe("Threshold 300000.00 TRY"));
        page.Find($"tr[data-rule-id='{DailyId}'] [data-testid='rule-enabled']").TextContent.ShouldBe("Yes");
        page.FindAll("form[data-testid='rule-form']").ShouldBeEmpty();
        gateway.To(HttpMethod.Put, RulesPath + "/" + DailyId).Single().Body.ShouldBe("""{"thresholdMinor":30000000,"enabled":true}""");
        gateway.To(HttpMethod.Get, RulesPath).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.005")]
    public void An_amount_rule_without_a_readable_threshold_sends_nothing(string text)
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']"));
        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();

        page.Find("input[name='threshold']").Change(text);
        page.Find("button[data-testid='rule-save']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='rule-error']").TextContent.ShouldContain("threshold"));
        gateway.To(HttpMethod.Put, RulesPath + "/" + MaxSingleId).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", "60")]
    [InlineData("10", "")]
    [InlineData("-1", "60")]
    [InlineData("1.5", "60")]
    [InlineData("10", "sixty")]
    public void A_velocity_rule_without_readable_numbers_sends_nothing(string count, string window)
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{VelocityId}'] button[data-testid='rule-edit']"));
        page.Find($"tr[data-rule-id='{VelocityId}'] button[data-testid='rule-edit']").Click();

        page.Find("input[name='max-count']").Change(count);
        page.Find("input[name='window-seconds']").Change(window);
        page.Find("button[data-testid='rule-save']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='rule-error']"));
        gateway.To(HttpMethod.Put, RulesPath + "/" + VelocityId).ShouldBeEmpty();
    }

    [Fact]
    public void The_apis_problem_for_a_rejected_rule_is_shown_and_the_form_stays_open()
    {
        var gateway = Gateway().On(HttpMethod.Put, RulesPath + "/" + MaxSingleId, Problem(HttpStatusCode.BadRequest,
            """{"type":"urn:ledgerline:problem:validation-failed","title":"Validation failed","status":400,"errors":{"rule":["Supply positive parameters for this rule code and leave all other parameters null."]}}"""));
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']"));
        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();

        page.Find("input[name='threshold']").Change("0");
        page.Find("button[data-testid='rule-save']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Validation failed"));
        page.Find("[data-testid='problem-field']").TextContent.ShouldContain("positive parameters");
        page.Find("form[data-testid='rule-form']");
        page.Find($"tr[data-rule-id='{MaxSingleId}'] [data-testid='rule-parameters']").TextContent.ShouldBe("Threshold 50000.00 TRY");
    }

    [Fact]
    public void Clicking_Edit_again_on_the_open_rule_keeps_what_the_input_shows()
    {
        var gateway = Gateway().On(HttpMethod.Put, RulesPath + "/" + MaxSingleId,
            Json(HttpStatusCode.OK, RuleJson(MaxSingleId, "MaxSingleAmount", "TRY", thresholdMinor: 123_450)));
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']"));
        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();
        page.Find("input[name='threshold']").Change("1234.50");

        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();
        page.Find("input[name='threshold']").GetAttribute("value").ShouldBe("1234.50");
        page.Find("button[data-testid='rule-save']").Click();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Put, RulesPath + "/" + MaxSingleId).Count.ShouldBe(1));
        gateway.To(HttpMethod.Put, RulesPath + "/" + MaxSingleId).Single().Body.ShouldBe("""{"thresholdMinor":123450,"enabled":true}""");
    }

    [Fact]
    public void The_kind_of_a_rule_is_shown_and_all_when_it_has_none()
    {
        var rules = """{"items":[""" + string.Join(",",
            RuleJson(MaxSingleId, "MaxSingleAmount", "TRY", thresholdMinor: 5_000_000, kind: "MerchantPayment"),
            RuleJson(DailyId, "DailyAmountLimit", "TRY", thresholdMinor: 20_000_000)) + "]}";
        using var context = CreateContext(new StubGateway().OnGet(RulesPath, Json(HttpStatusCode.OK, rules)), "/admin/risk-rules");

        var page = context.Render<RiskRules>();

        page.WaitForAssertion(() => page.FindAll("tr[data-testid='rule-row']").Count.ShouldBe(2));
        page.FindAll("[data-testid='rule-kind']").Select(cell => cell.TextContent).ShouldBe(["MerchantPayment", "all"]);
        page.Find("thead").TextContent.ShouldContain("Kind");
    }

    [Fact]
    public void Cancel_closes_the_form_without_a_request()
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/admin/risk-rules");
        var page = context.Render<RiskRules>();
        page.WaitForAssertion(() => page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']"));
        page.Find($"tr[data-rule-id='{MaxSingleId}'] button[data-testid='rule-edit']").Click();

        page.Find("button[data-testid='rule-cancel']").Click();

        page.FindAll("form[data-testid='rule-form']").ShouldBeEmpty();
        gateway.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void A_403_is_shown_as_a_problem_and_not_as_a_redirect()
    {
        using var context = CreateContext(new StubGateway().OnGet(RulesPath, Status(HttpStatusCode.Forbidden)), "/admin/risk-rules");

        var page = context.Render<RiskRules>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Forbidden"));
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Risk_rules_with_an_ended_session_show_a_login_link_and_do_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/admin/risk-rules", tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<RiskRules>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fadmin%2Frisk-rules");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }
}
