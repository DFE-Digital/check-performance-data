# How to get access to the service

The service runs in four environments. To use one, you need a DfE Sign-in account in the matching
DfE Sign-in environment, with access to a school.

| Environment | Address | DfE Sign-in environment |
|---|---|---|
| Development | https://check-performance-data-development.test.teacherservices.cloud/ | Test: https://test-services.signin.education.gov.uk/ |
| QA | https://check-performance-data-qa.test.teacherservices.cloud/ | Test: https://test-services.signin.education.gov.uk/ |
| Preproduction | https://preproduction.check-performance-data.education.gov.uk/ | Preproduction: https://pp-services.signin.education.gov.uk/ |
| Production | https://check-performance-data.education.gov.uk/ | Production: https://services.signin.education.gov.uk/ |

## Get an account

1. Create an account in the DfE Sign-in environment from the table.
2. Ask for access to a school.
3. Wait for the email from DfE Sign-in that confirms your access. This can take about 24 hours.
4. Tell a member of the development team that you have access. They add you to the service.

## Which school to choose

**Development** has made-up data for these schools:

| School | LAESTAB | Data |
|---|---|---|
| Kingsmead School | 860/4070 | Included and not included pupils |
| Minehead Middle School | 933/4290 | Included and not included pupils |
| Eastbrook School | 301/4023 | Not included pupils only |
| Alderwood School | 850/2729 | Included pupils only |
| Abingdon School (independent) | 931/6095 | Included and not included pupils |

**QA and preproduction** have no made-up data. A school has data there only when an admin has
loaded the supplier files for it. Ask the development team which schools to use.

**Production** holds real data that the suppliers send.
