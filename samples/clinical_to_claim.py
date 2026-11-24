#!/usr/bin/env python3
"""Synthetic clinical-to-claim journey. No real payer connection."""
import json, os, urllib.request
base=os.getenv("FHIR_BASE","http://localhost:8080/fhir")
def create(kind, **fields):
    payload={"resourceType":kind,**fields}
    req=urllib.request.Request(base+"/"+kind,json.dumps(payload).encode(),{"Content-Type":"application/fhir+json"})
    with urllib.request.urlopen(req) as response:
        result=json.load(response)
        assert response.status==201
    ref=kind+"/"+result["id"]
    print(ref)
    return {"reference":ref}
def coding(system,code):
    return {"coding":[{"system":system,"code":code}]}
patient=create("Patient",name=[{"family":"Example","given":["Alex"]}])
doctor=create("Practitioner",name=[{"family":"Sharma"}])
provider=create("Organization",name="Demo Clinic")
payer=create("Organization",name="Demo Insurer")
encounter=create("Encounter",status="finished",**{"class":{"system":"http://terminology.hl7.org/CodeSystem/v3-ActCode","code":"AMB"}},subject=patient,participant=[{"individual":doctor}])
condition=create("Condition",subject=patient,encounter=encounter,code=coding("http://snomed.info/sct","44054006"))
coverage=create("Coverage",status="active",beneficiary=patient,payor=[payer],subscriberId="DEMO-001")
date="2026-11-24"
eligibility=create("CoverageEligibilityRequest",status="active",purpose=["validation"],patient=patient,created=date,insurer=payer,provider=provider,insurance=[{"coverage":coverage}])
create("CoverageEligibilityResponse",status="active",purpose=["validation"],patient=patient,created=date,request=eligibility,outcome="complete",insurer=payer,insurance=[{"coverage":coverage,"inforce":True}])
claim_type=coding("http://terminology.hl7.org/CodeSystem/claim-type","professional")
claim=create("Claim",status="active",type=claim_type,use="claim",patient=patient,created=date,provider=provider,insurer=payer,priority=coding("http://terminology.hl7.org/CodeSystem/processpriority","normal"),insurance=[{"sequence":1,"focal":True,"coverage":coverage}],diagnosis=[{"sequence":1,"diagnosisReference":condition}],item=[{"sequence":1,"productOrService":{"text":"Synthetic outpatient consultation"},"net":{"value":100,"currency":"USD"}}],total={"value":100,"currency":"USD"})
create("ClaimResponse",status="active",type=claim_type,use="claim",patient=patient,created=date,insurer=payer,request=claim,outcome="complete",item=[{"itemSequence":1,"adjudication":[{"category":coding("http://terminology.hl7.org/CodeSystem/adjudication","benefit"),"amount":{"value":80,"currency":"USD"}}]}],payment={"type":{"text":"Simulated payment"},"amount":{"value":80,"currency":"USD"}})
print("Synthetic journey complete; eligibility and payment outcomes were scripted, not adjudicated.")
