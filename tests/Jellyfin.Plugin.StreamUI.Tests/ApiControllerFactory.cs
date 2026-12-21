using Jellyfin.Plugin.StreamUI.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamUI.Tests;

internal static class ApiControllerFactory
{
    /// <summary>
    /// Creates the controller with the given services, and null for those a test has no use for.
    /// </summary>
    public static StreamUiController Create(params object[] services)
    {
        var constructor = typeof(StreamUiController).GetConstructors().Single();
        var arguments = constructor.GetParameters()
            .Select(p => services.FirstOrDefault(p.ParameterType.IsInstanceOfType))
            .ToArray();
        var controller = (StreamUiController)constructor.Invoke(arguments);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }
}
