using StudioMute;

static class ErrorChecks
{
    static void Expect(bool ok, string check)
    {
        if(!ok)throw new Exception(check);
    }

    public static async Task Run()
    {
        string folder=Directory.CreateTempSubdirectory("StudioMute-error-test-").FullName;
        var core=Path.Combine(folder,"core-error.pending");
        var ui=Path.Combine(folder,"ui-error.pending");
        int calls=0;
        string content="";
        Task<FeedbackOutcome?> Drain(FeedbackOutcome outcome) =>
            ErrorDelivery.Drain(folder,true,(v,body,token)=>{
                calls++;content=body;return Task.FromResult(outcome);
            },CancellationToken.None);
        try{
            Expect(ErrorDelivery.Enabled(folder),"default");
            Expect(await Drain(FeedbackOutcome.Sent)==null && calls==0,"no startup telemetry");
            File.WriteAllText(core,"0.8.8|private_token");
            await Drain(FeedbackOutcome.Sent);
            Expect(calls==0&&!File.Exists(core),"no arbitrary text");
            ErrorDelivery.Record(folder,ErrorDelivery.Category(new IOException("private_token")));
            File.WriteAllText(core,"0.8.8|core-panic");
            string gate = Path.Combine(folder,"reporting.lock");
            File.WriteAllText(gate,"unrelated");
            Expect(await Drain(FeedbackOutcome.Sent)==null && File.ReadAllText(gate)=="unrelated" && calls==0,"unexpected lock file preserved");
            File.Delete(gate);
            Expect(await Drain(FeedbackOutcome.Timeout)==FeedbackOutcome.Timeout,"failure handling");
            Expect(calls==1 && !content.Contains("private_token") && content.Contains("核心异常终止") && content.Contains("文件读写"),"categories");
            Expect(File.Exists(ui)&&File.Exists(core),"retain on failure");
            await Drain(FeedbackOutcome.Sent);
            Expect(calls==1,"rate limited");
            File.SetLastWriteTimeUtc(Path.Combine(folder,"reporting.lock"),DateTime.UtcNow.AddHours(-2));
            Expect(await Drain(FeedbackOutcome.Duplicate)==FeedbackOutcome.Duplicate&&!File.Exists(ui)&&!File.Exists(core),"duplicate received");
            ErrorDelivery.Record(folder,"ui-render");
            ErrorDelivery.SetEnabled(folder,false);
            ErrorDelivery.Record(folder,"ui-crash");
            Expect(!ErrorDelivery.Enabled(folder)&&!File.Exists(ui),"opt out purges queue");
            File.WriteAllText(core,"0.8.8|core-failure");
            Expect(await Drain(FeedbackOutcome.Sent)==null && calls==2,"no sends when off");
            ErrorDelivery.SetEnabled(folder,true);
            Expect(!File.Exists(core),"no backfill");
            File.WriteAllText(core,"0.8.8|core-failure");
            File.SetLastWriteTimeUtc(core,DateTime.UtcNow.AddDays(-8));
            await Drain(FeedbackOutcome.Sent);
            Expect(!File.Exists(core)&&calls==2,"expire stale report");
            Console.WriteLine("PASS: default-on sanitized crash queue, bounded retry, expiry, opt-out, no backfill.");
        }finally{
            foreach(var name in new[]{"core-error.pending","ui-error.pending","reporting.lock","reporting.disabled"})
                File.Delete(Path.Combine(folder,name));
            Directory.Delete(folder);
        }
    }
}
