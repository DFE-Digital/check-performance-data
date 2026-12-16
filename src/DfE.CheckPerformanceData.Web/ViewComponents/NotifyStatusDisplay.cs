using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

/// <summary>Which of the two renderings of the Notify status the caller wants.</summary>
public enum NotifyStatusDisplay { Banner, ServiceLine }
