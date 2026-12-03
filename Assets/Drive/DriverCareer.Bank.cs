using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

public sealed partial class DriverCareer
{
    const int BankPageSize=5, BankPageFactor=10000, MaxReportBytes=4096, MaxReportFooterBytes=160;
    [Serializable] internal sealed class BankPageData
    {
        public int code,count,day,shiftDay,revision;
        public string accountKey;
        public List<CareerEntry> lines=new();
        public List<CareerDay> totals=new();
    }

    // A bank query contains only a day and page. The host always reads the guest's own account.
    int requestedBank=-1, sentBank=-1, sentBankDay=-1, sentBankRevision=-1;
    string sentBankAccount;
    BankPageData receivedBank,localBankPage;
    CareerAccount localBankAccount;
    float nextBankRequest;
    static int BankCode(int day,int page)=>(day*BankPageFactor)+page;
    internal BankPageData ReadBank(CareerAccount account,int code)
    {
        int day=code/BankPageFactor;
        int skip=code%BankPageFactor*BankPageSize;
        var result=new BankPageData{code=code,day=day,shiftDay=shift.day,revision=account.messageSerial,accountKey=account.key};
        if(day==0)
        {
            result.count=account.dayHistory.Count;
            for(int i=account.dayHistory.Count-1-skip;i>=0&&result.totals.Count<BankPageSize;i--)
                result.totals.Add(account.dayHistory[i]);
            return result;
        }
        for(int i=account.ledger.Count-1;i>=0;i--)
        {
            var entry=account.ledger[i];
            if(entry.day!=day)continue;
            if(result.count++>=skip&&result.lines.Count<BankPageSize)result.lines.Add(entry);
        }
        return result;
    }

    BankPageData BankPage(CareerAccount account,int day,int page)
    {
        int code=BankCode(day,page);
        if(!Guest)
        {
            if(localBankAccount!=account||localBankPage?.code!=code||localBankPage.shiftDay!=shift.day||
                localBankPage.revision!=account.messageSerial)
            {
                localBankAccount=account;
                localBankPage=ReadBank(account,code);
            }
            return localBankPage;
        }
        if(receivedBank?.code==code&&receivedBank.accountKey==account.key&&receivedBank.shiftDay==shift.day&&
            receivedBank.revision==account.messageSerial)return receivedBank;
        if(Time.unscaledTime>=nextBankRequest)
        {
            Act("bank",code);
            nextBankRequest=Time.unscaledTime+1;
        }
        return null;
    }

    BankPageData BankUpdate(CareerAccount account)
    {
        if(requestedBank<0||requestedBank==sentBank&&shift.day==sentBankDay&&
            account.messageSerial==sentBankRevision&&account.key==sentBankAccount)return null;
        sentBank=requestedBank;
        sentBankDay=shift.day;
        sentBankRevision=account.messageSerial;
        sentBankAccount=account.key;
        var page=ReadBank(account,sentBank);
        for(int i=0;i<page.lines.Count;i++)page.lines[i]=WireEntry(page.lines[i]);
        return page;
    }

    void ClearGuestBank()
    {
        receivedBank=null;
        nextBankRequest=0;
    }
    CareerAccount PublicView(CareerAccount host,string recipient)
    {
        var result=new CareerAccount{key=host.key};
        foreach(var job in host.jobs)
        {
            if(job.district!=session.Location.id||!job.ride&&job.helper!=recipient)continue;
            result.jobs.Add(new CareerJob{id=job.id,district=job.district,ride=job.ride,package=job.package,
                aboard=job.aboard,scared=job.scared,hasExitStop=job.hasExitStop,exitStop=WireStop(job.exitStop),
                pickup=WireStop(job.pickup),drop=job.ride?null:WireStop(job.drop),driver=job.driver,vehicle=job.vehicle,helper=job.helper,
                cargoType=job.cargoType,cargoLoss=job.cargoLoss,estimate=job.ride?0:job.estimate,
                elapsed=job.ride?0:job.elapsed,allowance=job.ride?0:job.allowance});
        }
        for(int i=host.entries.Count-1;i>=0&&result.entries.Count<4;i--)
        {
            var entry=host.entries[i];
            if(entry.wreckExit)result.entries.Add(new CareerEntry{job=entry.job,wreckExit=true});
        }
        return result;
    }

    void ResetBankSync()
    {
        requestedBank=sentBank=-1;
        ClearGuestBank();
    }

    static string WireText(string value,int limit)
    {
        if(value==null||value.Length<=limit)return value;
        if(char.IsHighSurrogate(value[limit-1]))limit--;
        return value.Substring(0,limit)+"…";
    }
    static CareerStreets.Stop WireStop(CareerStreets.Stop stop)=>stop==null?null:new CareerStreets.Stop
    {
        name=WireText(stop.name,120),street=WireText(stop.street,120),door=stop.door,curb=stop.curb,node=stop.node
    };
    static CareerJob WireJob(CareerJob job)=>new CareerJob
    {
        id=job.id,customer=job.customer,preference=job.preference,stars=job.stars,vehicle=job.vehicle,
        ride=job.ride,aboard=job.aboard,scared=job.scared,rough=job.rough,wrongSide=job.wrongSide,
        package=job.package,premiumRide=job.premiumRide,vipRide=job.vipRide,cargoType=job.cargoType,
        cargoLoss=job.cargoLoss,blamedCargoLoss=job.blamedCargoLoss,expiresAt=job.expiresAt,selectAfter=job.selectAfter,
        offerSlot=job.offerSlot,district=job.district,driver=job.driver,helper=job.helper,pickup=WireStop(job.pickup),
        drop=WireStop(job.drop),exitStop=WireStop(job.exitStop),hasExitStop=job.hasExitStop,
        estimate=job.estimate,elapsed=job.elapsed,allowance=job.allowance,metres=job.metres,travelled=job.travelled,baseCents=job.baseCents
    };
    static CareerEntry WireEntry(CareerEntry entry)=>new CareerEntry
    {
        wreckExit=entry.wreckExit,reviewed=entry.reviewed,day=entry.day,minutes=entry.minutes,
        category=WireText(entry.category,48),job=entry.job,basePay=entry.basePay,bonus=entry.bonus,
        tip=entry.tip,fine=entry.fine,stars=entry.stars,label=WireText(entry.label,160),reason=WireText(entry.reason,220)
    };
    static string WireReport(string report)
    {
        if(string.IsNullOrEmpty(report))return "";
        if(Encoding.UTF8.GetByteCount(report)<=MaxReportBytes)return report;

        const string notice="\nMore itemized entries are available in Bank.\n";
        int lastLine=report.LastIndexOf('\n');
        string footer=lastLine<0?"":Utf8Prefix(report.Substring(lastLine+1),MaxReportFooterBytes);
        string body=lastLine<0?report:report.Substring(0,lastLine);
        int bodyBudget=MaxReportBytes-Encoding.UTF8.GetByteCount(notice)-Encoding.UTF8.GetByteCount(footer);
        string prefix=Utf8Prefix(body,bodyBudget);
        if(prefix.Length<body.Length)
        {
            int lastWholeLine=prefix.LastIndexOf('\n');
            if(lastWholeLine>0)prefix=prefix.Substring(0,lastWholeLine);
        }
        return prefix+notice+footer;
    }
    static string Utf8Prefix(string value,int budget)
    {
        int low=0,high=value.Length;
        while(low<high)
        {
            int mid=low+(high-low+1)/2;
            if(Encoding.UTF8.GetByteCount(value.AsSpan(0,mid))<=budget)low=mid;
            else high=mid-1;
        }
        if(low>0&&low<value.Length&&char.IsHighSurrogate(value[low-1]))low--;
        return value.Substring(0,low);
    }
    CareerAccount PrivateView(CareerAccount account)
    {
        return new CareerAccount{key=account.key,balance=account.balance,opening=account.opening,
            reputation=account.reputation,highestTier=account.highestTier,reviews=account.reviews,
            message=WireText(account.message,320),messageSerial=account.messageSerial,priorReport=WireReport(account.priorReport),
            entries=account.entries.GetRange(Mathf.Max(0,account.entries.Count-12),Mathf.Min(12,account.entries.Count)).ConvertAll(WireEntry),
            jobs=account.jobs.FindAll(job=>job.district==session.Location.id).ConvertAll(WireJob),offers=account.offers.ConvertAll(WireJob)};
    }
}
